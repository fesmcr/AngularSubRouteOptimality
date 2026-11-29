namespace AngularSubRouteOptimality;

/// <summary>How the sub-paths of a variable pair run between subNodeStart and subNodeDest.</summary>
public enum PairKind
{
    /// <summary>Simple bubble: the sub-paths share no interior node at all.</summary>
    Bubble,

    /// <summary>Superbubble (Onodera et al. 2013): sub-paths touch inside, but no node is common to all.</summary>
    Superbubble,

    /// <summary>Chain (Paten et al. 2018): bubbles in a row, joined at nodes every sub-path must pass.</summary>
    Chain,
}

/// <summary>
/// A pair (subNodeStart, subNodeDest) between which global shortest paths run along different sub-paths.
/// BubbleCount: bubbles in a row between them (1 unless the pair is a chain).
/// </summary>
public readonly record struct VariablePair(int SubNodeStart, int SubNodeDest, int SubPathCount, PairKind Kind, int BubbleCount);

/// <summary>One sub-path subNodeStart..subNodeDest and the global paths (origin, destination) that run along it.</summary>
public sealed record SubPath(List<int> Nodes, double Cost, bool IsCanonical, List<(int NodeStart, int NodeDest)> GlobalPaths);

/// <summary>
/// In a node metric every piece of a shortest path is itself shortest, so all global paths
/// through subNodeStart and then subNodeDest share one sub-path subNodeStart..subNodeDest. In the
/// angular metric that piece depends on how the global path arrives at subNodeStart and where it
/// goes after subNodeDest. This finds such pairs and, for one pair, the distinct sub-paths with the
/// global paths that produce them.
/// </summary>
public static class SubPaths
{
    /// <summary>
    /// A sub-path found by a walk: its hash, second and next-to-last node, and where it came from
    /// (nodeDest, first edge, number of edges), so its nodes can be walked again.
    /// </summary>
    private readonly record struct FoundSubPath(ulong Hash, int SecondNode, int BeforeLastNode, int NodeDest, int FirstEdge, int EdgeCount);

    /// <summary>
    /// All pairs (subNodeStart, subNodeDest) with two or more distinct sub-paths, kept only where the
    /// sub-paths split right at subNodeStart and meet again right at subNodeDest (at least two
    /// different second nodes and two different next-to-last nodes) — otherwise a closer pair already
    /// shows the same split. A pair and its way back count once. Sorted by the number of sub-paths, descending.
    /// </summary>
    /// <remarks>
    /// The piece of a global path after subNodeStart is fixed by the edge it arrived by (or the start
    /// at subNodeStart) and by nodeDest, so per subNodeStart it is enough to walk from each arrival
    /// that some path to nodeDest actually uses.
    /// Sub-paths are compared by a hash of their nodes; nothing is stored per path.
    /// </remarks>
    public static List<VariablePair> FindPairs(AngularPaths paths)
    {
        Network network = paths.Network;
        int nodeCount = network.NodeCount;
        var foundPairs = new List<VariablePair>();

        // Per thread: distinct sub-paths subNodeStart..subNodeDest, indexed by subNodeDest (reused, cleared after each subNodeStart)
        Parallel.For(0, nodeCount,
            () => new List<FoundSubPath>?[nodeCount],
            (subNodeStart, _, subPathsEndingAt) =>
        {
            // subNodeDest cells filled for this subNodeStart: only they are checked and cleared
            var touchedNodes = new List<int>();

            for (int nodeDest = 0; nodeDest < nodeCount; nodeDest++)
            {
                if (nodeDest == subNodeStart) continue;

                // Global path starts at subNodeStart itself
                Walk(nodeDest, paths.StartEdge(subNodeStart, nodeDest));

                // Global path arrives by inEdge (only arrivals real paths use)
                foreach (int inEdge in network.InEdges[subNodeStart])
                    if (paths.IsUsed(inEdge, nodeDest)) Walk(nodeDest, paths.NextEdge(inEdge, nodeDest));
            }

            var localPairs = new List<VariablePair>();

            foreach (int subNodeDest in touchedNodes)
            {
                var subPathsToSubNodeDest = subPathsEndingAt[subNodeDest]!;

                // Variable pair: 2+ sub-paths that split right at subNodeStart and meet right at subNodeDest
                if (subPathsToSubNodeDest.Count >= 2
                    && subPathsToSubNodeDest.Select(subPath => subPath.SecondNode).Distinct().Count() >= 2
                    && subPathsToSubNodeDest.Select(subPath => subPath.BeforeLastNode).Distinct().Count() >= 2)
                {
                    List<List<int>> subPathNodes = subPathsToSubNodeDest.Select(NodesOf).ToList();
                    int bubbleCount = CountBubbles(subPathNodes);
                    localPairs.Add(new VariablePair(subNodeStart, subNodeDest, subPathsToSubNodeDest.Count,
                        KindOf(subPathNodes, bubbleCount), bubbleCount));
                }

                subPathsEndingAt[subNodeDest] = null;
            }

            lock (foundPairs) foundPairs.AddRange(localPairs);
            return subPathsEndingAt;

            // Walks the path from subNodeStart towards nodeDest starting with the given edge and
            // records the sub-path subNodeStart..subNodeDest at every node subNodeDest it passes.
            void Walk(int nodeDest, int edge)
            {
                if (edge < 0) return;

                ulong hash = Seed(subNodeStart);
                int firstEdge = edge;
                int secondNode = network.EndNode[edge];
                int previousNode = subNodeStart;
                int edgeCount = 0;

                while (true)
                {
                    // Every node passed is a subNodeDest; hash now = sub-path subNodeStart..subNodeDest
                    int subNodeDest = network.EndNode[edge];
                    hash = Mix(hash, subNodeDest);
                    edgeCount++;

                    // Path may come back to subNodeStart: that is not a sub-path
                    if (subNodeDest != subNodeStart)
                    {
                        var subPathsToSubNodeDest = subPathsEndingAt[subNodeDest];

                        if (subPathsToSubNodeDest == null)
                        {
                            subPathsToSubNodeDest = new List<FoundSubPath>();
                            subPathsEndingAt[subNodeDest] = subPathsToSubNodeDest;
                            touchedNodes.Add(subNodeDest);
                        }

                        // Same sub-path from another global path: keep once
                        if (!subPathsToSubNodeDest.Exists(subPath => subPath.Hash == hash))
                            subPathsToSubNodeDest.Add(new FoundSubPath(hash, secondNode, previousNode, nodeDest, firstEdge, edgeCount));
                    }

                    if (subNodeDest == nodeDest) return;

                    previousNode = subNodeDest;
                    edge = paths.NextEdge(edge, nodeDest);
                }
            }

            // Nodes of a found sub-path: the same walk again, stopped after its number of edges
            List<int> NodesOf(FoundSubPath subPath)
            {
                var nodes = new List<int> { subNodeStart };
                int edge = subPath.FirstEdge;

                for (int i = 0; i < subPath.EdgeCount; i++)
                {
                    nodes.Add(network.EndNode[edge]);
                    edge = paths.NextEdge(edge, subPath.NodeDest);
                }

                return nodes;
            }
        }, _ => { });

        // Turns and lengths are the same both ways, so the way back is the same path reversed and (v, u)
        // mirrors (u, v): keep each pair once, as subNodeStart < subNodeDest. A pair whose mirror is missing
        // (a rare tie between equal costs) stays as it is.
        var foundKeys = new HashSet<(int, int)>(foundPairs.Select(pair => (pair.SubNodeStart, pair.SubNodeDest)));
        return foundPairs
            .Where(pair => pair.SubNodeStart < pair.SubNodeDest || !foundKeys.Contains((pair.SubNodeDest, pair.SubNodeStart)))
            .OrderByDescending(pair => pair.SubPathCount)
            .ThenBy(pair => pair.SubNodeStart)
            .ThenBy(pair => pair.SubNodeDest)
            .ToList();
    }

    /// <summary>Chain if there are bubbles in a row, else bubble if the sub-paths share no node inside, else superbubble.</summary>
    private static PairKind KindOf(List<List<int>> subPaths, int bubbleCount)
    {
        if (bubbleCount > 1) return PairKind.Chain;
        if (IsSimpleBubble(subPaths)) return PairKind.Bubble;
        return PairKind.Superbubble;
    }

    /// <summary>True when no interior node is on two sub-paths: the sub-paths touch only at their ends.</summary>
    private static bool IsSimpleBubble(List<List<int>> subPaths)
    {
        var seenNodes = new HashSet<int>();

        foreach (List<int> subPath in subPaths)
            // Interior nodes only (without its two ends)
            for (int i = 1; i < subPath.Count - 1; i++)
                if (!seenNodes.Add(subPath[i])) return false; // already on another sub-path

        return true;
    }

    /// <summary>
    /// Bubbles in a row: cut the sub-paths at their cut nodes and count the pieces where they differ.
    /// 1 for a bubble or superbubble, 2+ for a chain.
    /// </summary>
    private static int CountBubbles(List<List<int>> subPaths)
    {
        int subNodeStart = subPaths[0][0];
        int subNodeDest = subPaths[0][^1];
        var cutNodes = new List<int> { subNodeStart };
        cutNodes.AddRange(CutNodes(subPaths));
        cutNodes.Add(subNodeDest);

        int bubbleCount = 0;

        for (int i = 0; i + 1 < cutNodes.Count; i++)
        {
            // Pieces between two neighbouring cut nodes: a bubble if they are not all the same
            List<List<int>> pieces = subPaths.Select(subPath => Piece(subPath, cutNodes[i], cutNodes[i + 1])).ToList();
            if (pieces.Any(piece => !piece.SequenceEqual(pieces[0])))
                bubbleCount++;
        }

        return bubbleCount;
    }

    /// <summary>
    /// Interior nodes that cannot be bypassed: every way from subNodeStart to subNodeDest over the edges
    /// of all sub-paths glued together passes them (dominators). In order along the sub-paths.
    /// Just "on every sub-path" is not enough: two sub-paths may pass shared nodes in opposite order,
    /// and then the start of one and the end of the other make a way around.
    /// </summary>
    private static List<int> CutNodes(List<List<int>> subPaths)
    {
        int subNodeStart = subPaths[0][0];
        int subNodeDest = subPaths[0][^1];

        // Candidates: interior nodes on every sub-path (none for most pairs: nothing more to check)
        var commonNodes = new HashSet<int>(subPaths[0].GetRange(1, subPaths[0].Count - 2));
        foreach (List<int> subPath in subPaths)
            commonNodes.IntersectWith(subPath);
        if (commonNodes.Count == 0) return new List<int>();

        // Edges of all sub-paths glued together: node -> next nodes
        var nextNodes = new Dictionary<int, List<int>>();
        foreach (List<int> subPath in subPaths)
            for (int i = 0; i + 1 < subPath.Count; i++)
            {
                if (!nextNodes.TryGetValue(subPath[i], out List<int>? next))
                {
                    next = new List<int>();
                    nextNodes[subPath[i]] = next;
                }

                if (!next.Contains(subPath[i + 1])) next.Add(subPath[i + 1]);
            }

        // A candidate is a cut node if subNodeDest cannot be reached without it
        return subPaths[0]
            .Where(node => commonNodes.Contains(node) && !CanReach(nextNodes, subNodeStart, subNodeDest, node))
            .Distinct()
            .ToList();
    }

    /// <summary>True if toNode can be reached from fromNode over nextNodes without passing avoidNode.</summary>
    private static bool CanReach(Dictionary<int, List<int>> nextNodes, int fromNode, int toNode, int avoidNode)
    {
        var visited = new HashSet<int> { fromNode, avoidNode };
        var toVisit = new Stack<int>();
        toVisit.Push(fromNode);

        while (toVisit.Count > 0)
        {
            int node = toVisit.Pop();
            if (node == toNode) return true;
            if (!nextNodes.TryGetValue(node, out List<int>? next)) continue;

            foreach (int nextNode in next)
                if (visited.Add(nextNode)) toVisit.Push(nextNode);
        }

        return false;
    }

    /// <summary>Part of a sub-path from one node to another.</summary>
    private static List<int> Piece(List<int> subPath, int fromNode, int toNode)
    {
        int fromIndex = subPath.IndexOf(fromNode);
        int toIndex = subPath.IndexOf(toNode);
        return subPath.GetRange(fromIndex, toIndex - fromIndex + 1);
    }

    /// <summary>
    /// Every distinct sub-path subNodeStart..subNodeDest of the global shortest paths and the paths
    /// (nodeStart, nodeDest) that run along it, the canonical shortest path from subNodeStart to
    /// subNodeDest first, then by number of global paths. Scans all paths.
    /// </summary>
    public static List<SubPath> ForPair(AngularPaths paths, int subNodeStart, int subNodeDest)
    {
        Network network = paths.Network;
        int nodeCount = network.NodeCount;
        var groupsByHash = new Dictionary<ulong, (List<int> Nodes, List<(int NodeStart, int NodeDest)> GlobalPaths)>();
        Parallel.For(0, nodeCount, nodeStart =>
        {
            var localGroupsByHash = new Dictionary<ulong, (List<int> Nodes, List<(int NodeStart, int NodeDest)> GlobalPaths)>();
            var subPathNodes = new List<int>();
            for (int nodeDest = 0; nodeDest < nodeCount; nodeDest++)
            {
                if (nodeStart == nodeDest) continue;
                subPathNodes.Clear();
                int nodeCurrent = nodeStart;
                int edge = paths.StartEdge(nodeStart, nodeDest);

                while (true)
                {
                    if (nodeCurrent == subNodeStart && subPathNodes.Count == 0) 
                        subPathNodes.Add(subNodeStart);
                    else if (subPathNodes.Count > 0) 
                        subPathNodes.Add(nodeCurrent);

                    if (nodeCurrent == subNodeDest && subPathNodes.Count > 1) 
                        break;

                    if (edge < 0)
                    {
                        subPathNodes.Clear();
                        break;
                    }

                    nodeCurrent = network.EndNode[edge];
                    edge = paths.NextEdge(edge, nodeDest);
                }

                if (subPathNodes.Count < 2) continue;

                ulong hash = Seed(subNodeStart);

                for (int i = 1; i < subPathNodes.Count; i++) 
                    hash = Mix(hash, subPathNodes[i]);

                if (!localGroupsByHash.TryGetValue(hash, out var group))
                {
                    group = (new List<int>(subPathNodes), new List<(int NodeStart, int NodeDest)>());
                    localGroupsByHash[hash] = group;
                }

                group.GlobalPaths.Add((nodeStart, nodeDest));
            }

            lock (groupsByHash)
            {
                foreach (var (hash, localGroup) in localGroupsByHash)
                    if (groupsByHash.TryGetValue(hash, out var existingGroup)) 
                        existingGroup.GlobalPaths.AddRange(localGroup.GlobalPaths);
                    else 
                        groupsByHash[hash] = localGroup;
            }
        });

        List<int> canonicalPath = paths.Path(subNodeStart, subNodeDest);
        return groupsByHash.Values
            .Select(group => new SubPath(
                group.Nodes,
                paths.Cost(group.Nodes),
                group.Nodes.SequenceEqual(canonicalPath),
                group.GlobalPaths.OrderBy(globalPath => globalPath.NodeStart).ThenBy(globalPath => globalPath.NodeDest).ToList()))
            .OrderByDescending(subPath => subPath.IsCanonical)
            .ThenByDescending(subPath => subPath.GlobalPaths.Count)
            .ToList();
    }

    // Sub-path hash: Seed(subNodeStart), then Mix with every following node.
    //   0xCBF29CE484222325 — the 64-bit FNV-1a offset basis: just a non-zero "random" start.
    //   0x9E3779B97F4A7C15 — 2^64 / φ (golden ratio): spreads close node ids (5, 6, 7) far apart.
    //   0xBF58476D1CE4E5B9 and hash >> 31 — the SplitMix64 finalizer: flipping one input bit flips
    //   about half of the output bits.
    private static ulong Seed(int subNodeStart) => Mix(0xCBF29CE484222325UL, subNodeStart);

    private static ulong Mix(ulong hash, int node)
    {
        hash ^= (ulong)(node + 1) * 0x9E3779B97F4A7C15UL;
        hash *= 0xBF58476D1CE4E5B9UL;
        return hash ^ (hash >> 31);
    }
}
