using System.Globalization;

namespace AngularSubRouteOptimality.Cli;

// Run from anywhere (dotnet run --project src/AngularSubRouteOptimality.Cli, or Start in the IDE).
public static class Program
{
    // One segment per row: x1,y1,x2,y2. The csproj copies data/*.csv next to the program.
    //const string NetworkFile = "data/big-dipper.csv";
    const string NetworkFile = "data/city-network.csv"; // a city street network, cut to 2.5 km around its centre

    // Cost = AngleWeight × Σ turn angles (radians) + LengthWeight × length.
    // Pure angular: 1 and 0. Pure metric: 0 and 1.
    const double AngleWeight = 1;
    const double LengthWeight = 0;

    // How many variable pairs to print
    const int TopPairs = 10;

    public static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

        Network network = Network.ReadCsv(Path.Combine(AppContext.BaseDirectory, NetworkFile));
        AngularPaths paths = AngularPaths.Compute(network, AngleWeight, LengthWeight);
        Console.WriteLine($"Network: {network.NodeCount} nodes, {network.EdgeCount} edges");

        // 1. Compact next-matrix and the check that it rebuilds exactly the same paths.
        CompactNext compact = CompactNext.BuildGlobal(paths);
        long mismatches = compact.CountMismatches(paths);

        // Memory, 4 bytes per int. Compact: node next-matrix (node × destination), one byte per
        // exception out-edge index, one int per exception row start (+1 for the end of the last row).
        // Edge-to-node: start edge (node × destination) + next edge (edge × destination).
        int nodeCount = network.NodeCount;
        long compactBytes = 4L * nodeCount * nodeCount + compact.ExceptionOutIndexCount + 4L * (compact.ExceptionCount + 1);
        long edgeToNodeBytes = 4L * nodeCount * nodeCount + 4L * network.EdgeCount * nodeCount;

        Console.WriteLine();
        Console.WriteLine($"Compact next: {compact.ExceptionCount} exceptions of {compact.ReachablePairCount} reachable pairs");
        Console.WriteLine($"  memory: {compactBytes} bytes vs edge-to-node next {edgeToNodeBytes} bytes");
        Console.WriteLine($"  paths differing from the edge-to-node next-matrix: {mismatches}");

        // 2. Pairs whose sub-path depends on the global path.
        List<VariablePair> pairs = SubPaths.FindPairs(paths);
        Console.WriteLine();
        int bubbleCount = pairs.Count(pair => pair.Kind == PairKind.Bubble);
        int superbubbleCount = pairs.Count(pair => pair.Kind == PairKind.Superbubble);
        int chainCount = pairs.Count(pair => pair.Kind == PairKind.Chain);
        Console.WriteLine($"Variable pairs: {pairs.Count} ({bubbleCount} bubbles, {superbubbleCount} superbubbles, {chainCount} chains)");
        foreach (VariablePair pair in pairs.Take(TopPairs))
            Console.WriteLine($"  ({pair.SubNodeStart}, {pair.SubNodeDest}): {pair.SubPathCount} sub-paths, {pair.Kind.ToString().ToLower()}");

        // Chains with the most bubbles in a row
        Console.WriteLine("Longest chains:");
        foreach (VariablePair pair in pairs.OrderByDescending(pair => pair.BubbleCount).Take(TopPairs))
            Console.WriteLine($"  ({pair.SubNodeStart}, {pair.SubNodeDest}): {pair.BubbleCount} bubbles, {pair.SubPathCount} sub-paths");

        // 3. Sub-paths of the first variable pair (the one with the most sub-paths) and the global
        //    paths that run along them. On the Big Dipper it is (3, 5): Megrez, Merak.
        if (pairs.Count == 0) return;
        VariablePair topPair = pairs[0];
        Console.WriteLine();
        Console.WriteLine($"Pair ({topPair.SubNodeStart}, {topPair.SubNodeDest}):");
        foreach (SubPath subPath in SubPaths.ForPair(paths, topPair.SubNodeStart, topPair.SubNodeDest))
        {
            string nodes = string.Join(" ", subPath.Nodes);
            string globalPaths = string.Join(" ", subPath.GlobalPaths.Select(globalPath => $"{globalPath.NodeStart}->{globalPath.NodeDest}"));
            string canonical = subPath.IsCanonical ? $" = shortest {topPair.SubNodeStart}..{topPair.SubNodeDest}" : "";
            Console.WriteLine($"  [{nodes}]{canonical}, cost {subPath.Cost:F3}, global paths: {globalPaths}");
        }
    }
}
