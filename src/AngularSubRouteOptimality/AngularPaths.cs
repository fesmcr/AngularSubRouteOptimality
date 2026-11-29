namespace AngularSubRouteOptimality;

/// <summary>
/// All-pairs angular shortest paths.
/// <para>
/// The cost of a path is <c>AngleWeight × Σ turn angles (radians) + LengthWeight × length</c>.
/// Turns live between edges, so the search runs on the dual graph: states are edges, and the
/// cost of continuing from arrivalEdge into edge is <c>AngleWeight × turn(arrivalEdge, edge) + LengthWeight × length(edge)</c>.
/// U-turns are allowed and cost AngleWeight × π.
/// </para>
/// <para>
/// One reverse Dijkstra over edges per nodeDest gives the cost-to-go from every edge. From it
/// two matrices are stored: <see cref="StartEdge"/>[nodeStart, nodeDest] — the first edge of the
/// path from nodeStart to nodeDest — and the <b>edge-to-node next-matrix</b> <see cref="NextEdge"/>[edge, nodeDest] —
/// the edge taken after edge on the way to nodeDest. Paths are rebuilt by walking it. Among
/// equal-cost steps the first one is taken (see docs/tie-breaking.md).
/// </para>
/// </summary>
public sealed class AngularPaths
{
    public Network Network { get; }
    public double AngleWeight { get; }
    public double LengthWeight { get; }
    private readonly int _nodeCount;
    private readonly double[] _distance; // [nodeStart * nodeCount + nodeDest]
    private readonly int[] _startEdge;   // [nodeStart * nodeCount + nodeDest], -1 = none
    private readonly int[] _nextEdge;    // [edge * nodeCount + nodeDest], -1 = edge ends in nodeDest (or nodeDest unreachable)
    private readonly bool[] _isUsed;     // [edge * nodeCount + nodeDest]: some global path to nodeDest runs along edge

    public double Distance(int nodeStart, int nodeDest) => _distance[(long)nodeStart * _nodeCount + nodeDest];
    public int StartEdge(int nodeStart, int nodeDest) => _startEdge[(long)nodeStart * _nodeCount + nodeDest];
    public int NextEdge(int edge, int nodeDest) => _nextEdge[(long)edge * _nodeCount + nodeDest];
    /// <summary>True when some shortest path to nodeDest runs along edge.</summary>
    public bool IsUsed(int edge, int nodeDest) => _isUsed[(long)edge * _nodeCount + nodeDest];

    private AngularPaths(Network network, double angleWeight, double lengthWeight)
    {
        Network = network;
        AngleWeight = angleWeight;
        LengthWeight = lengthWeight;
        _nodeCount = network.NodeCount;
        _distance = new double[(long)_nodeCount * _nodeCount];
        _startEdge = new int[(long)_nodeCount * _nodeCount];
        _nextEdge = new int[(long)network.EdgeCount * _nodeCount];
        _isUsed = new bool[(long)network.EdgeCount * _nodeCount];
    }

    /// <summary>Turn angle between two edges, radians (0 = straight on, π = U-turn).</summary>
    public double Turn(int fromEdge, int toEdge) =>
        Math.Acos(Math.Clamp(Network.DirectionX[fromEdge] * Network.DirectionX[toEdge]
                           + Network.DirectionY[fromEdge] * Network.DirectionY[toEdge], -1, 1));

    public double TurnCost(int fromEdge, int toEdge) => AngleWeight * Turn(fromEdge, toEdge);

    public double EdgeCost(int edge) => LengthWeight * Network.EdgeLength[edge];

    /// <summary>Cost of a node sequence: its weighted turns plus the weighted length.</summary>
    public double Cost(IReadOnlyList<int> path)
    {
        double cost = 0;
        int previousEdge = -1;
        for (int i = 0; i + 1 < path.Count; i++)
        {
            int edge = Network.FindEdge(path[i], path[i + 1]);
            cost += EdgeCost(edge);
            if (previousEdge >= 0) cost += TurnCost(previousEdge, edge);
            previousEdge = edge;
        }
        return cost;
    }

    /// <summary>The path from nodeStart to nodeDest as nodes; [nodeStart] when nodeStart == nodeDest, empty when nodeDest is unreachable.</summary>
    public List<int> Path(int nodeStart, int nodeDest)
    {
        var path = new List<int> { nodeStart };
        if (nodeStart == nodeDest) return path;
        int edge = StartEdge(nodeStart, nodeDest);
        if (edge < 0) return new List<int>();
        while (edge >= 0)
        {
            path.Add(Network.EndNode[edge]);
            edge = NextEdge(edge, nodeDest);
        }
        return path;
    }

    /// <summary>Paths for cost = angleWeight × Σ turns (radians) + lengthWeight × length. Pure angular: (1, 0).</summary>
    public static AngularPaths Compute(Network network, double angleWeight, double lengthWeight)
    {
        var result = new AngularPaths(network, angleWeight, lengthWeight);
        Parallel.For(0, network.NodeCount, () => new double[network.EdgeCount], (nodeDest, _, costToGo) =>
        {
            result.RunDualDijkstraEdgeToNode(nodeDest, costToGo);
            result.BuildLocalEdgeToNodeNext(nodeDest, costToGo);
            result.MarkUsedEdges(nodeDest);
            return costToGo;
        }, _ => { });
        return result;
    }

    /// <summary>
    /// Reverse Dijkstra on the dual graph (edges are its vertices) from every edge to nodeDest.
    /// costToGo[edge] = cheapest cost from the end of edge (entered by it) to nodeDest; 0 for edges into nodeDest.
    /// </summary>
    private void RunDualDijkstraEdgeToNode(int nodeDest, double[] costToGo)
    {
        Array.Fill(costToGo, double.PositiveInfinity);
        var queue = new PriorityQueue<int, double>();
        foreach (int edge in Network.InEdges[nodeDest])
        {
            costToGo[edge] = 0;
            queue.Enqueue(edge, 0);
        }
        while (queue.TryDequeue(out int edge, out double cost))
        {
            if (cost > costToGo[edge]) continue;
            double costFromEdgeStart = cost + EdgeCost(edge);
            foreach (int inEdge in Network.InEdges[Network.StartNode[edge]])
            {
                if (Network.EndNode[inEdge] == nodeDest) continue;
                double newCost = costFromEdgeStart + TurnCost(inEdge, edge);
                if (newCost < costToGo[inEdge])
                {
                    costToGo[inEdge] = newCost;
                    queue.Enqueue(inEdge, newCost);
                }
            }
        }
    }

    /// <summary>
    /// Fills StartEdge[·, nodeDest] and NextEdge[·, nodeDest]. At nodeCurrent the start positions are
    /// "path starts at nodeCurrent" and every edge into nodeCurrent; for each of them the cheapest edge
    /// out of nodeCurrent is taken (on a tie, the first one).
    /// </summary>
    private void BuildLocalEdgeToNodeNext(int nodeDest, double[] costToGo)
    {
        for (int nodeCurrent = 0; nodeCurrent < _nodeCount; nodeCurrent++)
        {
            long index = (long)nodeCurrent * _nodeCount + nodeDest;
            int[] inEdges = Network.InEdges[nodeCurrent];

            if (nodeCurrent == nodeDest)
            {
                _distance[index] = 0;
                _startEdge[index] = -1;
                foreach (int inEdge in inEdges)
                    _nextEdge[(long)inEdge * _nodeCount + nodeDest] = -1;

                continue;
            }

            int firstOutEdge = Network.FirstOutEdge[nodeCurrent];
            int lastOutEdge = Network.FirstOutEdge[nodeCurrent + 1] - 1;

            // All incoming edges + the case when the path starts at nodeCurrent itself.
            int startPositions = inEdges.Length + 1;

            for (int startPosition = 0; startPosition < startPositions; startPosition++)
            {
                int arrivalEdge = startPosition == 0 ? -1 : inEdges[startPosition - 1];

                // The cheapest edge out of nodeCurrent for this start position; -1 when nodeDest is unreachable.
                double bestCost = double.PositiveInfinity;
                int bestEdge = -1;
                for (int outEdge = firstOutEdge; outEdge <= lastOutEdge; outEdge++)
                {
                    double cost = StepCost(arrivalEdge, outEdge, costToGo);
                    if (cost < bestCost)
                    {
                        bestCost = cost;
                        bestEdge = outEdge;
                    }
                }

                if (startPosition == 0)
                {
                    _distance[index] = bestCost;
                    _startEdge[index] = bestEdge;
                }
                else
                    _nextEdge[(long)arrivalEdge * _nodeCount + nodeDest] = bestEdge;
            }
        }
    }

    private double StepCost(int arrivalEdge, int edge, double[] costToGo)
    {
        double turnCost = arrivalEdge < 0 ? 0 : TurnCost(arrivalEdge, edge);
        return turnCost + EdgeCost(edge) + costToGo[edge];
    }

    /// <summary>Marks the edges that global paths to nodeDest actually use: walk from every nodeStart.</summary>
    private void MarkUsedEdges(int nodeDest)
    {
        var stack = new Stack<int>();

        for (int nodeCurrent = 0; nodeCurrent < _nodeCount; nodeCurrent++)
            if (StartEdge(nodeCurrent, nodeDest) >= 0) 
                stack.Push(StartEdge(nodeCurrent, nodeDest));

        while (stack.TryPop(out int edge))
        {
            if (IsUsed(edge, nodeDest)) continue;

            _isUsed[(long)edge * _nodeCount + nodeDest] = true;

            int nextEdge = NextEdge(edge, nodeDest);

            if (nextEdge >= 0) 
                stack.Push(nextEdge);
        }
    }
}
