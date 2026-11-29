# Ties between steps of equal cost

When several edges out of a node lead to the destination at the same lowest cost, the code takes the first of them: the one to the node with the smallest number (`AngularPaths`, a strict `cost < bestCost`). Every route is still a shortest route. The rule only decides which of the equally short routes is returned.

With pure angles such ties are common: going round a block, a right turn then a left turn costs the same as a left turn then a right turn. With length in the cost they almost never happen.

The rule matters for the compact table. When two arrivals at the same node break the same tie differently, they get an exception row that the cost itself does not need. It also slightly changes which pairs count as variable pairs.

A smarter rule, not implemented: at each node, give every tie to the edge that is cheapest for the most arrivals ("voting"). On a full city network with pure angles, this removed about 4% of the exceptions.
