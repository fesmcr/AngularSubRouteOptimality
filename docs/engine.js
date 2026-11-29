// The C# library in plain JavaScript: Network, AngularPaths and SubPaths.FindPairs.
// Same steps and the same names, so the two can be read side by side.

// ---------------------------------------------------------------- Network

/** CSV rows "x1,y1,x2,y2" (a header row is skipped) -> [[x1, y1, x2, y2], ...] */
export function parseCsv(text) {
  const lines = [];
  for (const row of text.split(/\r?\n/)) {
    const fields = row.split(/[,;]/);
    if (fields.length < 4) continue;
    const coordinates = fields.slice(0, 4).map(Number);
    if (coordinates.some(Number.isNaN)) continue;
    lines.push(coordinates);
  }
  return lines;
}

/**
 * A street network from line segments: endpoints closer than the tolerance become one node, every
 * segment becomes two directed edges. Out-edges of a node are consecutive (CSR), as in Network.cs.
 */
export function buildNetwork(lines, tolerance = 1e-6) {
  const nodeIdByPosition = new Map();
  const nodeXList = [], nodeYList = [];
  function getOrAddNode(x, y) {
    const position = Math.round(x / tolerance) + ',' + Math.round(y / tolerance);
    let nodeId = nodeIdByPosition.get(position);
    if (nodeId === undefined) {
      nodeId = nodeXList.length;
      nodeIdByPosition.set(position, nodeId);
      nodeXList.push(x);
      nodeYList.push(y);
    }
    return nodeId;
  }

  // Zero-length and repeated segments are skipped
  const segments = [];
  const seenSegments = new Set();
  for (const [x1, y1, x2, y2] of lines) {
    const nodeU = getOrAddNode(x1, y1);
    const nodeV = getOrAddNode(x2, y2);
    const key = Math.min(nodeU, nodeV) + ',' + Math.max(nodeU, nodeV);
    if (nodeU !== nodeV && !seenSegments.has(key)) {
      seenSegments.add(key);
      segments.push([nodeU, nodeV]);
    }
  }

  const edges = [];
  for (const [nodeU, nodeV] of segments) edges.push([nodeU, nodeV], [nodeV, nodeU]);
  edges.sort((a, b) => a[0] - b[0] || a[1] - b[1]);

  const nodeCount = nodeXList.length;
  const edgeCount = edges.length;
  const firstOutEdge = new Int32Array(nodeCount + 1);
  for (const [nodeU] of edges) firstOutEdge[nodeU + 1]++;
  for (let nodeU = 0; nodeU < nodeCount; nodeU++) firstOutEdge[nodeU + 1] += firstOutEdge[nodeU];

  const network = {
    nodeCount, edgeCount,
    nodeX: Float64Array.from(nodeXList), nodeY: Float64Array.from(nodeYList),
    firstOutEdge,
    startNode: new Int32Array(edgeCount), endNode: new Int32Array(edgeCount),
    edgeLength: new Float64Array(edgeCount),
    directionX: new Float64Array(edgeCount), directionY: new Float64Array(edgeCount),
    localInIndex: new Int32Array(edgeCount),
    inEdges: null,
  };
  const inEdgeLists = Array.from({ length: nodeCount }, () => []);
  edges.forEach(([nodeU, nodeV], edge) => {
    network.startNode[edge] = nodeU;
    network.endNode[edge] = nodeV;
    const deltaX = network.nodeX[nodeV] - network.nodeX[nodeU];
    const deltaY = network.nodeY[nodeV] - network.nodeY[nodeU];
    const length = Math.sqrt(deltaX * deltaX + deltaY * deltaY);
    network.edgeLength[edge] = length;
    network.directionX[edge] = deltaX / length;
    network.directionY[edge] = deltaY / length;
    network.localInIndex[edge] = inEdgeLists[nodeV].length;
    inEdgeLists[nodeV].push(edge);
  });
  network.inEdges = inEdgeLists.map(list => Int32Array.from(list));

  // Turn angle for every (in-edge, out-edge) at every node, radians. Does not depend on the weights,
  // so it is computed once: turn at node = turns[turnStart[node] + localIn × outCount + localOut].
  network.turnStart = new Int32Array(nodeCount + 1);
  for (let node = 0; node < nodeCount; node++) {
    const outCount = firstOutEdge[node + 1] - firstOutEdge[node];
    network.turnStart[node + 1] = network.turnStart[node] + network.inEdges[node].length * outCount;
  }
  network.turns = new Float64Array(network.turnStart[nodeCount]);
  for (let node = 0; node < nodeCount; node++) {
    const outCount = firstOutEdge[node + 1] - firstOutEdge[node];
    network.inEdges[node].forEach((inEdge, localIn) => {
      for (let localOut = 0; localOut < outCount; localOut++) {
        const outEdge = firstOutEdge[node] + localOut;
        const dot = network.directionX[inEdge] * network.directionX[outEdge] + network.directionY[inEdge] * network.directionY[outEdge];
        network.turns[network.turnStart[node] + localIn * outCount + localOut] = Math.acos(Math.min(1, Math.max(-1, dot)));
      }
    });
  }
  return network;
}

// ---------------------------------------------------------------- AngularPaths

/** Min-heap of (cost, edge) pairs, like .NET PriorityQueue. */
class MinHeap {
  constructor() { this.costs = []; this.edges = []; }
  get size() { return this.costs.length; }
  push(edge, cost) {
    const costs = this.costs, edges = this.edges;
    let i = costs.length;
    costs.push(cost); edges.push(edge);
    while (i > 0) {
      const parent = (i - 1) >> 1;
      if (costs[parent] <= cost) break;
      costs[i] = costs[parent]; edges[i] = edges[parent];
      i = parent;
    }
    costs[i] = cost; edges[i] = edge;
  }
  pop() { // returns the edge; the cost is left in this.poppedCost
    const costs = this.costs, edges = this.edges;
    const topEdge = edges[0];
    this.poppedCost = costs[0];
    const lastCost = costs.pop(), lastEdge = edges.pop();
    const size = costs.length;
    if (size > 0) {
      let i = 0;
      while (true) {
        let child = 2 * i + 1;
        if (child >= size) break;
        if (child + 1 < size && costs[child + 1] < costs[child]) child++;
        if (costs[child] >= lastCost) break;
        costs[i] = costs[child]; edges[i] = edges[child];
        i = child;
      }
      costs[i] = lastCost; edges[i] = lastEdge;
    }
    return topEdge;
  }
}

/**
 * All-pairs paths for cost = angleWeight × Σ turns (radians) + lengthWeight × length, as AngularPaths.cs:
 * one reverse Dijkstra over edges per nodeDest, then startEdge[nodeStart, nodeDest] and the
 * edge-to-node next-matrix nextEdge[edge, nodeDest]. onProgress(done, total) is called now and then.
 */
export function computePaths(network, angleWeight, lengthWeight, onProgress) {
  const n = network.nodeCount, edgeCount = network.edgeCount;
  const { firstOutEdge, startNode, endNode, inEdges, localInIndex, turnStart } = network;
  const turnCost = network.turns.map(turn => angleWeight * turn);
  const edgeCost = network.edgeLength.map(length => lengthWeight * length);

  const startEdge = new Int32Array(n * n);     // [nodeStart * n + nodeDest], -1 = none
  const nextEdge = new Int32Array(edgeCount * n); // [edge * n + nodeDest], -1 = edge ends in nodeDest
  const isUsed = new Uint8Array(edgeCount * n);   // [edge * n + nodeDest]
  const costToGo = new Float64Array(edgeCount);
  const queue = new MinHeap();
  const stack = [];

  for (let nodeDest = 0; nodeDest < n; nodeDest++) {
    // Reverse Dijkstra: costToGo[edge] = cheapest cost from the end of edge to nodeDest
    costToGo.fill(Infinity);
    for (const edge of inEdges[nodeDest]) { costToGo[edge] = 0; queue.push(edge, 0); }
    while (queue.size > 0) {
      const edge = queue.pop();
      const cost = queue.poppedCost;
      if (cost > costToGo[edge]) continue;
      const nodeFrom = startNode[edge];
      if (nodeFrom === nodeDest) continue;
      const costFromEdgeStart = cost + edgeCost[edge];
      const outCount = firstOutEdge[nodeFrom + 1] - firstOutEdge[nodeFrom];
      const localOut = edge - firstOutEdge[nodeFrom];
      for (const inEdge of inEdges[nodeFrom]) {
        const newCost = costFromEdgeStart + turnCost[turnStart[nodeFrom] + localInIndex[inEdge] * outCount + localOut];
        if (newCost < costToGo[inEdge]) { costToGo[inEdge] = newCost; queue.push(inEdge, newCost); }
      }
    }

    // Cheapest out-edge for every start position at every node (on a tie, the first one)
    for (let nodeCurrent = 0; nodeCurrent < n; nodeCurrent++) {
      const ins = inEdges[nodeCurrent];
      if (nodeCurrent === nodeDest) {
        startEdge[nodeCurrent * n + nodeDest] = -1;
        for (const inEdge of ins) nextEdge[inEdge * n + nodeDest] = -1;
        continue;
      }
      const firstOut = firstOutEdge[nodeCurrent], outCount = firstOutEdge[nodeCurrent + 1] - firstOut;
      for (let startPosition = 0; startPosition <= ins.length; startPosition++) {
        let bestCost = Infinity, bestEdge = -1;
        for (let localOut = 0; localOut < outCount; localOut++) {
          const outEdge = firstOut + localOut;
          const turn = startPosition === 0 ? 0 : turnCost[turnStart[nodeCurrent] + (startPosition - 1) * outCount + localOut];
          const cost = turn + edgeCost[outEdge] + costToGo[outEdge];
          if (cost < bestCost) { bestCost = cost; bestEdge = outEdge; }
        }
        if (startPosition === 0) startEdge[nodeCurrent * n + nodeDest] = bestEdge;
        else nextEdge[ins[startPosition - 1] * n + nodeDest] = bestEdge;
      }
    }

    // Edges that global paths to nodeDest actually use
    for (let nodeCurrent = 0; nodeCurrent < n; nodeCurrent++) {
      const edge = startEdge[nodeCurrent * n + nodeDest];
      if (edge >= 0) stack.push(edge);
    }
    while (stack.length > 0) {
      const edge = stack.pop();
      if (isUsed[edge * n + nodeDest]) continue;
      isUsed[edge * n + nodeDest] = 1;
      const next = nextEdge[edge * n + nodeDest];
      if (next >= 0) stack.push(next);
    }

    if (onProgress && nodeDest % 50 === 0) onProgress(nodeDest, n);
  }
  return { network, angleWeight, lengthWeight, startEdge, nextEdge, isUsed };
}

/** The path from nodeStart to nodeDest as nodes; empty when unreachable. */
export function pathNodes(paths, nodeStart, nodeDest) {
  const n = paths.network.nodeCount;
  const path = [nodeStart];
  if (nodeStart === nodeDest) return path;
  let edge = paths.startEdge[nodeStart * n + nodeDest];
  if (edge < 0) return [];
  while (edge >= 0) {
    path.push(paths.network.endNode[edge]);
    edge = paths.nextEdge[edge * n + nodeDest];
  }
  return path;
}

// ---------------------------------------------------------------- SubPaths.FindPairs

// Sub-path hash: two 32-bit lanes instead of the 64-bit hash of SubPaths.cs (JS has no fast 64-bit ints)
function mix(hash, node, multiplier) {
  hash = Math.imul(hash ^ Math.imul(node + 1, 0x9E3779B1), multiplier);
  return hash ^ (hash >>> 15);
}

/**
 * Pairs (subNodeStart, subNodeDest) with two or more distinct sub-paths that split right at
 * subNodeStart and meet again right at subNodeDest, as SubPaths.FindPairs. Each pair:
 * { subNodeStart, subNodeDest, subPathCount, kind: 'bubble' | 'superbubble' | 'chain', bubbleCount }.
 */
export function findPairs(paths, onProgress) {
  const network = paths.network, n = network.nodeCount;
  const { startEdge, nextEdge, isUsed } = paths;
  const { endNode, inEdges } = network;
  const subPathsEndingAt = new Array(n).fill(null);
  const foundPairs = [];

  for (let subNodeStart = 0; subNodeStart < n; subNodeStart++) {
    const touchedNodes = [];

    // Walks the path from subNodeStart towards nodeDest starting with edge and records the
    // sub-path subNodeStart..subNodeDest at every node subNodeDest it passes
    const walk = (nodeDest, edge) => {
      if (edge < 0) return;
      let hash1 = mix(0x811C9DC5, subNodeStart, 0x85EBCA6B);
      let hash2 = mix(0x27D4EB2F, subNodeStart, 0xC2B2AE35);
      const firstEdge = edge, secondNode = endNode[edge];
      let previousNode = subNodeStart, edgeCount = 0;
      while (true) {
        const subNodeDest = endNode[edge];
        hash1 = mix(hash1, subNodeDest, 0x85EBCA6B);
        hash2 = mix(hash2, subNodeDest, 0xC2B2AE35);
        edgeCount++;
        if (subNodeDest !== subNodeStart) {
          let subPaths = subPathsEndingAt[subNodeDest];
          if (subPaths === null) {
            subPaths = [];
            subPathsEndingAt[subNodeDest] = subPaths;
            touchedNodes.push(subNodeDest);
          }
          // Same sub-path from another global path: keep once
          if (!subPaths.some(subPath => subPath.hash1 === hash1 && subPath.hash2 === hash2))
            subPaths.push({ hash1, hash2, secondNode, beforeLastNode: previousNode, nodeDest, firstEdge, edgeCount });
        }
        if (subNodeDest === nodeDest) return;
        previousNode = subNodeDest;
        edge = nextEdge[edge * n + nodeDest];
      }
    };

    // Nodes of a found sub-path: the same walk again, stopped after its number of edges
    const nodesOf = subPath => {
      const nodes = [subNodeStart];
      let edge = subPath.firstEdge;
      for (let i = 0; i < subPath.edgeCount; i++) {
        nodes.push(endNode[edge]);
        edge = nextEdge[edge * n + subPath.nodeDest];
      }
      return nodes;
    };

    for (let nodeDest = 0; nodeDest < n; nodeDest++) {
      if (nodeDest === subNodeStart) continue;
      walk(nodeDest, startEdge[subNodeStart * n + nodeDest]);           // path starts at subNodeStart
      for (const inEdge of inEdges[subNodeStart])                      // path arrives by inEdge
        if (isUsed[inEdge * n + nodeDest]) walk(nodeDest, nextEdge[inEdge * n + nodeDest]);
    }

    for (const subNodeDest of touchedNodes) {
      const subPaths = subPathsEndingAt[subNodeDest];
      if (subPaths.length >= 2
          && new Set(subPaths.map(subPath => subPath.secondNode)).size >= 2
          && new Set(subPaths.map(subPath => subPath.beforeLastNode)).size >= 2) {
        const subPathNodes = subPaths.map(nodesOf);
        const bubbleCount = countBubbles(subPathNodes);
        const kind = bubbleCount > 1 ? 'chain' : isSimpleBubble(subPathNodes) ? 'bubble' : 'superbubble';
        foundPairs.push({ subNodeStart, subNodeDest, subPathCount: subPaths.length, kind, bubbleCount });
      }
      subPathsEndingAt[subNodeDest] = null;
    }

    if (onProgress && subNodeStart % 50 === 0) onProgress(subNodeStart, n);
  }

  // The way back is the same path reversed, so (v, u) mirrors (u, v): keep each pair once, as subNodeStart <
  // subNodeDest. A pair whose mirror is missing (a rare tie between equal costs) stays as it is.
  const foundKeys = new Set(foundPairs.map(pair => pair.subNodeStart + ' ' + pair.subNodeDest));
  return foundPairs
    .filter(pair => pair.subNodeStart < pair.subNodeDest || !foundKeys.has(pair.subNodeDest + ' ' + pair.subNodeStart))
    .sort((a, b) => b.subPathCount - a.subPathCount || a.subNodeStart - b.subNodeStart || a.subNodeDest - b.subNodeDest);
}

/**
 * The distinct sub-paths subNodeStart..subNodeDest of all global paths, the shortest one from
 * subNodeStart to subNodeDest first. The same walks as findPairs, for one subNodeStart only.
 * Each: { nodes: the sub-path, trip: one real global path along it (all its nodes) }.
 */
export function subPathsOfPair(paths, subNodeStart, subNodeDest) {
  const network = paths.network, n = network.nodeCount;
  const { startEdge, nextEdge, isUsed } = paths;
  // sub-path (as text) -> every way a global path got onto it: its nodeDest and the edge it arrived by
  // (-1: it starts at subNodeStart), with a score: lower is a trip easier to see on both sides of the pair
  // (it goes on after subNodeDest about 12 edges, and arrives from elsewhere rather than starts at subNodeStart).
  const STARTS_HERE = 8;
  const candidates = new Map([[pathNodes(paths, subNodeStart, subNodeDest).join(' '), [{ nodeDest: subNodeDest, arrivalEdge: -1, score: 12 + STARTS_HERE }]]]);

  const walk = (nodeDest, arrivalEdge, edge) => {
    const nodes = [subNodeStart];
    while (edge >= 0) {
      const node = network.endNode[edge];
      nodes.push(node);
      edge = nextEdge[edge * n + nodeDest];
      if (node === subNodeDest) {
        let after = 0;
        for (let rest = edge; rest >= 0; rest = nextEdge[rest * n + nodeDest]) after++;
        const key = nodes.join(' ');
        if (!candidates.has(key)) candidates.set(key, []);
        candidates.get(key).push({ nodeDest, arrivalEdge, score: Math.abs(after - 12) + (arrivalEdge < 0 ? STARTS_HERE : 0) });
        return;
      }
      if (node === nodeDest) return;
    }
  };
  for (let nodeDest = 0; nodeDest < n; nodeDest++) {
    if (nodeDest === subNodeStart) continue;
    walk(nodeDest, -1, startEdge[subNodeStart * n + nodeDest]);
    for (const inEdge of network.inEdges[subNodeStart])
      if (isUsed[inEdge * n + nodeDest]) walk(nodeDest, inEdge, nextEdge[inEdge * n + nodeDest]);
  }

  // One trip per sub-path, its start and its end at least APART metres from those of the trips already chosen
  const takenEnds = [], takenStarts = [];
  return [...candidates].map(([key, options]) => {
    options.sort((a, b) => a.score - b.score);
    const option = options.find(o => farFrom(network, o.nodeDest, takenEnds)) ?? options[0];
    const trip = tripThrough(paths, option.arrivalEdge, subNodeStart, option.nodeDest, takenStarts);
    takenEnds.push(trip[trip.length - 1]);
    takenStarts.push(trip[0]);
    return { nodes: key.split(' ').map(Number), trip };
  });
}

const APART = 120;   // metres between the starts (and between the flags) of the trips drawn for one pair

function farFrom(network, node, others) {
  return others.every(other => Math.hypot(network.nodeX[node] - network.nodeX[other], network.nodeY[node] - network.nodeY[other]) >= APART);
}

/**
 * A real global path to nodeDest that arrives at subNodeStart by arrivalEdge (or starts there when -1).
 * Of all such paths the one whose part before subNodeStart is closest to 12 edges and whose start is
 * APART from the takenStarts (if there is one).
 */
function tripThrough(paths, arrivalEdge, subNodeStart, nodeDest, takenStarts) {
  if (arrivalEdge < 0) return pathNodes(paths, subNodeStart, nodeDest);
  const network = paths.network, n = network.nodeCount;
  let best = null, bestScore = Infinity;
  for (let nodeStart = 0; nodeStart < n; nodeStart++) {
    let edge = paths.startEdge[nodeStart * n + nodeDest];
    let before = 0;
    while (edge >= 0 && edge !== arrivalEdge) { edge = paths.nextEdge[edge * n + nodeDest]; before++; }
    if (edge !== arrivalEdge) continue;
    const score = Math.abs(before + 1 - 12) + (farFrom(network, nodeStart, takenStarts) ? 0 : 1000);
    if (score < bestScore) { bestScore = score; best = nodeStart; }
  }
  return pathNodes(paths, best, nodeDest);
}

/** True when no interior node is on two sub-paths. */
function isSimpleBubble(subPaths) {
  const seenNodes = new Set();
  for (const subPath of subPaths)
    for (let i = 1; i < subPath.length - 1; i++) {
      if (seenNodes.has(subPath[i])) return false;
      seenNodes.add(subPath[i]);
    }
  return true;
}

/** Bubbles in a row: cut at the cut nodes, count the pieces where the sub-paths differ. */
function countBubbles(subPaths) {
  const cut = [subPaths[0][0], ...cutNodes(subPaths), subPaths[0][subPaths[0].length - 1]];
  let bubbleCount = 0;
  for (let i = 0; i + 1 < cut.length; i++) {
    const pieces = subPaths.map(subPath => piece(subPath, cut[i], cut[i + 1]).join(' '));
    if (pieces.some(p => p !== pieces[0])) bubbleCount++;
  }
  return bubbleCount;
}

/** Interior nodes on every sub-path that no way over the glued sub-path edges can bypass (dominators). */
function cutNodes(subPaths) {
  const subNodeStart = subPaths[0][0], subNodeDest = subPaths[0][subPaths[0].length - 1];
  let commonNodes = new Set(subPaths[0].slice(1, -1));
  for (const subPath of subPaths) {
    const onPath = new Set(subPath);
    commonNodes = new Set([...commonNodes].filter(node => onPath.has(node)));
  }
  if (commonNodes.size === 0) return [];

  const nextNodes = new Map();
  for (const subPath of subPaths)
    for (let i = 0; i + 1 < subPath.length; i++) {
      if (!nextNodes.has(subPath[i])) nextNodes.set(subPath[i], new Set());
      nextNodes.get(subPath[i]).add(subPath[i + 1]);
    }

  const canReachAvoiding = avoidNode => {
    const visited = new Set([subNodeStart, avoidNode]);
    const toVisit = [subNodeStart];
    while (toVisit.length > 0) {
      const node = toVisit.pop();
      if (node === subNodeDest) return true;
      for (const nextNode of nextNodes.get(node) ?? [])
        if (!visited.has(nextNode)) { visited.add(nextNode); toVisit.push(nextNode); }
    }
    return false;
  };
  return [...new Set(subPaths[0].filter(node => commonNodes.has(node) && !canReachAvoiding(node)))];
}

function piece(subPath, fromNode, toNode) {
  return subPath.slice(subPath.indexOf(fromNode), subPath.indexOf(toNode) + 1);
}
