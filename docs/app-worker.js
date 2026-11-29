// The heavy work off the page: the network, the paths for the current weights, pairs and bubbles.
import { parseCsv, buildNetwork, computePaths, findPairs, subPathsOfPair } from './engine.js';

let network = null, paths = null;

self.onmessage = async ({ data }) => {
  if (data.type === 'load') {
    network = buildNetwork(parseCsv(await (await fetch(data.csvUrl)).text()));
    let longest = 0;
    for (const length of network.edgeLength) longest = Math.max(longest, length);
    self.postMessage({ type: 'network', network: {
      nodeCount: network.nodeCount, edgeCount: network.edgeCount, nodeX: network.nodeX, nodeY: network.nodeY,
      startNode: network.startNode, endNode: network.endNode, edgeLength: network.edgeLength, longest } });
  }

  if (data.type === 'paths') {
    paths = computePaths(network, data.angleWeight, data.lengthWeight,
      (done, total) => self.postMessage({ type: 'progress', task: 'paths', share: done / total }));
    // A copy for the page: it rebuilds the route between the two marks itself, also while pairs are being found here
    self.postMessage({ type: 'paths', id: data.id, startEdge: paths.startEdge, nextEdge: paths.nextEdge });
  }

  if (data.type === 'pairs') {
    const pairs = findPairs(paths, (done, total) => self.postMessage({ type: 'progress', task: 'pairs', share: done / total }));
    const count = kind => pairs.filter(pair => pair.kind === kind).length;
    const longestChains = [...pairs].sort((a, b) => b.bubbleCount - a.bubbleCount || b.subPathCount - a.subPathCount).slice(0, 10);
    self.postMessage({ type: 'pairs', id: data.id, total: pairs.length,
      bubbles: count('bubble'), superbubbles: count('superbubble'), chains: count('chain'),
      mostSubPaths: pairs.slice(0, 10), longestChains });
  }

  if (data.type === 'subPaths')
    self.postMessage({ type: 'subPaths', id: data.id, pair: data.pair, ways: subPathsOfPair(paths, data.pair.subNodeStart, data.pair.subNodeDest) });
};
