using System.Globalization;

namespace AngularSubRouteOptimality;

/// <summary>
/// A street network read from line segments. Line endpoints closer than the tolerance are
/// merged into one node; every segment becomes two directed edges (u→v and v→u). Edges are stored in
/// CSR order: the edges out of node u are <c>FirstOutEdge[u] .. FirstOutEdge[u + 1] - 1</c>.
/// </summary>
public sealed class Network
{
    public double[] NodeX { get; }
    public double[] NodeY { get; }
    public int[] FirstOutEdge { get; }
    /// <summary>Per edge: start node, end node, length and unit direction.</summary>
    public int[] StartNode { get; }
    public int[] EndNode { get; }
    public double[] EdgeLength { get; }
    public double[] DirectionX { get; }
    public double[] DirectionY { get; }
    /// <summary>Per node: edges ending in it.</summary>
    public int[][] InEdges { get; }

    // Per edge: its local index among the edges into its end node.
    private readonly int[] _localInIndex;

    public int NodeCount => NodeX.Length;
    /// <summary>Directed edges: twice the number of segments.</summary>
    public int EdgeCount => EndNode.Length;

    private Network(double[] nodeX, double[] nodeY, List<(int NodeU, int NodeV)> segments)
    {
        NodeX = nodeX;
        NodeY = nodeY;
        int nodeCount = nodeX.Length;
        var edges = segments
            .SelectMany(segment => new[] { segment, (segment.NodeV, segment.NodeU) })
            .OrderBy(edge => edge.Item1)
            .ThenBy(edge => edge.Item2)
            .ToArray();

        FirstOutEdge = new int[nodeCount + 1];
        foreach (var (nodeU, _) in edges) FirstOutEdge[nodeU + 1]++;
        for (int nodeU = 0; nodeU < nodeCount; nodeU++) FirstOutEdge[nodeU + 1] += FirstOutEdge[nodeU];

        int edgeCount = edges.Length;
        StartNode = new int[edgeCount];
        EndNode = new int[edgeCount];
        EdgeLength = new double[edgeCount];
        DirectionX = new double[edgeCount];
        DirectionY = new double[edgeCount];
        _localInIndex = new int[edgeCount];
        var inEdgeLists = Enumerable.Range(0, nodeCount).Select(_ => new List<int>()).ToArray();
        for (int edge = 0; edge < edgeCount; edge++)
        {
            var (nodeU, nodeV) = edges[edge];
            StartNode[edge] = nodeU;
            EndNode[edge] = nodeV;
            double deltaX = nodeX[nodeV] - nodeX[nodeU];
            double deltaY = nodeY[nodeV] - nodeY[nodeU];
            EdgeLength[edge] = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
            DirectionX[edge] = deltaX / EdgeLength[edge];
            DirectionY[edge] = deltaY / EdgeLength[edge];
            _localInIndex[edge] = inEdgeLists[nodeV].Count;
            inEdgeLists[nodeV].Add(edge);
        }
        InEdges = inEdgeLists.Select(list => list.ToArray()).ToArray();
    }

    /// <summary>Builds the network; zero-length and repeated segments are skipped.</summary>
    public static Network FromLines(IEnumerable<(double X1, double Y1, double X2, double Y2)> lines, double tolerance = 1e-6)
    {
        var nodeIdByPosition = new Dictionary<(long, long), int>();
        var nodeXList = new List<double>();
        var nodeYList = new List<double>();
        int GetOrAddNode(double x, double y)
        {
            var position = ((long)Math.Round(x / tolerance), (long)Math.Round(y / tolerance));
            if (!nodeIdByPosition.TryGetValue(position, out int nodeId))
            {
                nodeId = nodeXList.Count;
                nodeIdByPosition[position] = nodeId;
                nodeXList.Add(x);
                nodeYList.Add(y);
            }
            return nodeId;
        }

        var segments = new List<(int, int)>();
        var seenSegments = new HashSet<(int, int)>();
        foreach (var (x1, y1, x2, y2) in lines)
        {
            int nodeU = GetOrAddNode(x1, y1);
            int nodeV = GetOrAddNode(x2, y2);
            if (nodeU != nodeV && seenSegments.Add((Math.Min(nodeU, nodeV), Math.Max(nodeU, nodeV))))
                segments.Add((nodeU, nodeV));
        }
        return new Network(nodeXList.ToArray(), nodeYList.ToArray(), segments);
    }

    /// <summary>Reads a CSV with one segment per row: x1,y1,x2,y2 (a header row is skipped).</summary>
    public static Network ReadCsv(string path, double tolerance = 1e-6) =>
        FromLines(File.ReadLines(path)
            .Select(line => line.Split(',', ';'))
            .Where(fields => fields.Length >= 4 && double.TryParse(fields[0], NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            .Select(fields => fields.Take(4).Select(field => double.Parse(field, CultureInfo.InvariantCulture)).ToArray())
            .Select(coordinates => (coordinates[0], coordinates[1], coordinates[2], coordinates[3])), tolerance);

    // Global edge number ↔ local index among the edges out of / into one node (0, 1, 2...).
    // Out-edges of a node are consecutive (CSR), so the local index is just an offset.

    /// <summary>Global edge → its local index among the edges out of its start node.</summary>
    public int ToLocalOutIndex(int edge) => edge - FirstOutEdge[StartNode[edge]];

    /// <summary>Local out-edge index of node → global edge.</summary>
    public int ToGlobalOutEdge(int node, int localOutIndex) => FirstOutEdge[node] + localOutIndex;

    /// <summary>Global edge → its local index among the edges into its end node.</summary>
    public int ToLocalInIndex(int edge) => _localInIndex[edge];

    /// <summary>Local in-edge index of node → global edge.</summary>
    public int ToGlobalInEdge(int node, int localInIndex) => InEdges[node][localInIndex];

    /// <summary>Edge u→v.</summary>
    public int FindEdge(int nodeU, int nodeV)
    {
        for (int edge = FirstOutEdge[nodeU]; edge < FirstOutEdge[nodeU + 1]; edge++)
            if (EndNode[edge] == nodeV) return edge;
        throw new ArgumentException($"No edge {nodeU}->{nodeV}.");
    }
}
