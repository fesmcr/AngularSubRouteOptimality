namespace AngularSubRouteOptimality;

/// <summary>
/// A node next-matrix <c>next[nodeCurrent][nodeDest]</c> plus a small exception table — enough to
/// rebuild every angular shortest path without the edge-to-node next-matrix (edge × destination).
/// <para>
/// The step out of nodeCurrent towards nodeDest depends only on the edge the path arrived by, never
/// on nodeStart. Where all paths to nodeDest that pass nodeCurrent leave it by the same step,
/// <c>next[nodeCurrent][nodeDest]</c> is that node. Otherwise <c>next[nodeCurrent][nodeDest] = -(exceptionRow + 2)</c>
/// points to an exception row: one step per start position of nodeCurrent (startPosition 0 = the
/// path starts at nodeCurrent, startPosition i + 1 = the path arrives by the i-th edge into nodeCurrent),
/// stored as the index of the outgoing edge of nodeCurrent. <c>-1</c> means nodeCurrent == nodeDest
/// or nodeDest is unreachable.
/// </para>
/// </summary>
public sealed class CompactNext
{
    private readonly Network _network;
    private readonly int _nodeCount;
    private readonly int[] _nextNode;
    private readonly int[] _exceptionRowStart;
    private readonly byte[] _exceptionOutIndices;

    public int ExceptionCount => _exceptionRowStart.Length - 1;
    /// <summary>Pairs (nodeCurrent, nodeDest) with nodeCurrent ≠ nodeDest and nodeDest reachable: every pair that has a path, so a step in next[nodeCurrent][nodeDest].</summary>
    public long ReachablePairCount { get; }

    /// <summary>Out-edge indices in all exception rows together (one byte each).</summary>
    public int ExceptionOutIndexCount => _exceptionOutIndices.Length;

    private CompactNext(Network network, int[] nextNode, int[] exceptionRowStart, byte[] exceptionOutIndices, long reachablePairCount)
    {
        _network = network;
        _nodeCount = network.NodeCount;
        _nextNode = nextNode;
        _exceptionRowStart = exceptionRowStart;
        _exceptionOutIndices = exceptionOutIndices;
        ReachablePairCount = reachablePairCount;
    }

    // A cell of next holds one of three things:
    //   0, 1, 2, ...  the next node;
    //   NoStep (-1)   nodeCurrent == nodeDest or nodeDest is unreachable;
    //   -2, -3, ...   an exception row, shifted by 2 past NoStep: row 0 is -2, row 1 is -3, ...
    private const int NoStep = -1;

    // First pass only: "an exception row goes here"; its number is written in the second pass.
    private const int ExceptionRowPending = -2;

    private static int EncodeExceptionRow(int exceptionRow) => -(exceptionRow + 2);
    private static int DecodeExceptionRow(int nextCell) => -(nextCell + 2);
    private static bool IsExceptionCell(int nextCell) => nextCell <= -2;

    /// <summary>An exception row found in the first pass: nodeCurrent and its out-edge indices (nodeDest is the list it is in).</summary>
    private readonly record struct ExceptionRow(int NodeCurrent, byte[] OutIndices);

    public static CompactNext BuildGlobal(AngularPaths paths)
    {
        Network network = paths.Network;
        int nodeCount = network.NodeCount;
        var nextNode = new int[(long)nodeCount * nodeCount];
        var exceptionRowsByDestination = new List<ExceptionRow>?[nodeCount];
        long totalReachablePairCount = 0;

        Parallel.For(0, nodeCount, nodeDest =>
        {
            List<ExceptionRow>? exceptionRows = null; 
            long reachablePairCount = 0; // Only for statistics
    
            for (int nodeCurrent = 0; nodeCurrent < nodeCount; nodeCurrent++)
            {
                long index = (long)nodeCurrent * nodeCount + nodeDest;
                int startEdge = paths.StartEdge(nodeCurrent, nodeDest);

                // If -1, then nodeCurrent == nodeDest or there is no way from nodeCurrent to nodeDest
                if (startEdge < 0)
                {
                    nextNode[index] = NoStep;
                    continue;
                }

                reachablePairCount++;
                int[] inEdges = network.InEdges[nodeCurrent];
                bool needsExceptionRow = false;

                // Here we check if node-to-node path (via stored StartEdge) is same as from any inedge-to-node
                foreach (int inEdge in inEdges)
                    if (paths.IsUsed(inEdge, nodeDest) && paths.NextEdge(inEdge, nodeDest) != startEdge)
                    {
                        needsExceptionRow = true;
                        break;
                    }

                // Store as usual
                if (!needsExceptionRow)
                {
                    nextNode[index] = network.EndNode[startEdge];
                    continue;
                }

                // Store as exception for each in edge
                var outIndices = new byte[inEdges.Length + 1];

                // Case when path starts at node itself
                outIndices[0] = (byte)network.ToLocalOutIndex(startEdge);

                for (int i = 0; i < inEdges.Length; i++)
                    outIndices[i + 1] = paths.IsUsed(inEdges[i], nodeDest)
                        ? (byte)network.ToLocalOutIndex(paths.NextEdge(inEdges[i], nodeDest))
                        : outIndices[0];
                                
                if (exceptionRows == null)
                    exceptionRows = new List<ExceptionRow>();

                exceptionRows.Add(new ExceptionRow(nodeCurrent, outIndices));
                nextNode[index] = ExceptionRowPending;
            }
            exceptionRowsByDestination[nodeDest] = exceptionRows;
            Interlocked.Add(ref totalReachablePairCount, reachablePairCount);
        });

        var exceptionRowStart = new List<int> { 0 };
        var exceptionOutIndices = new List<byte>();

        for (int nodeDest = 0; nodeDest < nodeCount; nodeDest++)
        {
            if (exceptionRowsByDestination[nodeDest] == null) continue;

            foreach (ExceptionRow row in exceptionRowsByDestination[nodeDest]!)
            {
                int exceptionRow = exceptionRowStart.Count - 1;
                nextNode[(long)row.NodeCurrent * nodeCount + nodeDest] = EncodeExceptionRow(exceptionRow);
                exceptionOutIndices.AddRange(row.OutIndices);
                exceptionRowStart.Add(exceptionOutIndices.Count);
            }
        }

        return new CompactNext(network, nextNode, exceptionRowStart.ToArray(), exceptionOutIndices.ToArray(), totalReachablePairCount);
    }

    /// <summary>True when next[nodeCurrent][nodeDest] points to an exception row.</summary>
    public bool IsException(int nodeCurrent, int nodeDest) => IsExceptionCell(_nextNode[(long)nodeCurrent * _nodeCount + nodeDest]);

    /// <summary>The path from nodeStart to nodeDest rebuilt from next + exceptions.</summary>
    public List<int> Path(int nodeStart, int nodeDest)
    {
        var path = new List<int> { nodeStart };
        int nodeCurrent = nodeStart;
        int startPosition = 0;
        while (nodeCurrent != nodeDest)
        {
            int nextCell = _nextNode[(long)nodeCurrent * _nodeCount + nodeDest];
            if (nextCell == NoStep) return new List<int>();

            int edge;

            if (IsExceptionCell(nextCell))
            {
                int exceptionRow = DecodeExceptionRow(nextCell);
                edge = _network.ToGlobalOutEdge(nodeCurrent, _exceptionOutIndices[_exceptionRowStart[exceptionRow] + startPosition]);
            }
            else
                edge = _network.FindEdge(nodeCurrent, nextCell); // nextCell is the next node

            nodeCurrent = _network.EndNode[edge];
            startPosition = _network.ToLocalInIndex(edge) + 1;
            path.Add(nodeCurrent);
        }
        return path;
    }

    /// <summary>Pairs (nodeStart, nodeDest) whose rebuilt path differs from the edge-to-node next-matrix path (should be 0).</summary>
    public long CountMismatches(AngularPaths paths)
    {
        long mismatchCount = 0;
        Parallel.For(0, _nodeCount, nodeStart =>
        {
            long localMismatchCount = 0;

            for (int nodeDest = 0; nodeDest < _nodeCount; nodeDest++)
                if (!Path(nodeStart, nodeDest).SequenceEqual(paths.Path(nodeStart, nodeDest))) 
                    localMismatchCount++;

            Interlocked.Add(ref mismatchCount, localMismatchCount);
        });
        return mismatchCount;
    }
}
