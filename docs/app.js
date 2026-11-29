// The page: the night map of a city street network, two marks with the shortest route between them and a toy car on it,
// the two weights of the route cost, and on request the pairs and bubbles for those weights.
// The work is done in app-worker.js; the page only draws.

const INK = { midnight: '#011E35', deep: '#072A43', rail: '#1C4566', cream: '#FDE3B4', coral: '#FB7C5E', mustard: '#E8B04B' };
const WARM = ['#FB7C5E', '#E8B04B', '#FDE3B4', '#F4A0B4', '#F59A52', '#E2533B'];
const SPEED = 0.06;      // car speed: share of the map's width a second
const PAUSE = 1.2;       // seconds a car waits at the end before it starts again

const svg = document.getElementById('svg');
const $ = id => document.getElementById(id);
const NS = 'http://www.w3.org/2000/svg';
function el(name, attributes = {}, parent = svg) {
  const node = document.createElementNS(NS, name);
  for (const [key, value] of Object.entries(attributes)) node.setAttribute(key, value);
  parent.appendChild(node);
  return node;
}
const pathD = points => 'M ' + points.map(([x, y]) => `${x.toFixed(1)} ${y.toFixed(1)}`).join(' L ');

// ── State ──
let plate = null;          // the picture: centre, metres across, size in pixels
let network = null;        // nodes and edges, from the worker
let at = [];               // every node in the pixels of the picture
let paths = null;          // startEdge and nextEdge for the current weights
let weightsId = 0, pathsBusy = false, pathsWanted = false, pairsBusy = false;
let origin = 0, destination = 0, route = [];
let view = null;           // the visible part of the picture: x, y, width, height

// ── Layers ──
const image = el('image', { preserveAspectRatio: 'none' });
const routeLayer = el('g'), pairLayer = el('g'), markLayer = el('g'), carLayer = el('g');
const routeUnder = el('path', { fill: 'none', stroke: INK.midnight, 'stroke-width': 9, 'stroke-linecap': 'round', 'stroke-linejoin': 'round', 'vector-effect': 'non-scaling-stroke', 'stroke-opacity': 0.6 }, routeLayer);
const routeLine = el('path', { fill: 'none', stroke: INK.coral, 'stroke-width': 4.5, 'stroke-linecap': 'round', 'stroke-linejoin': 'round', 'vector-effect': 'non-scaling-stroke' }, routeLayer);

/** A toy car from above, its nose to the right (the film's car). */
function toyCar(ink, parent = carLayer) {
  const body = el('g', {}, parent);
  for (const side of [-1, 1]) el('path', { d: `M 19 ${6 * side} L 80 ${21 * side} L 80 ${1 * side} Z`, fill: INK.cream, 'fill-opacity': 0.2 }, body);
  el('rect', { x: -21, y: -12, width: 42, height: 24, rx: 7, fill: ink, stroke: INK.midnight, 'stroke-width': 3.5 }, body);
  el('rect', { x: -10, y: -8, width: 18, height: 16, rx: 3.5, fill: INK.midnight, 'fill-opacity': 0.82 }, body);
  for (const side of [-1, 1]) el('circle', { cx: 19.5, cy: 6.5 * side, r: 2.8, fill: '#FFF6DC' }, body);
  return body;
}
/** The start of a trip: a round mark in the trip's ink. */
function startMark(ink, parent = markLayer) {
  const group = el('g', {}, parent);
  el('circle', { r: 20, fill: 'transparent' }, group);
  el('circle', { r: 9, fill: ink, stroke: INK.midnight, 'stroke-width': 3.5 }, group);
  return group;
}
/** The end of a trip: a small flag in the trip's ink. */
function flag(ink, parent = markLayer) {
  const group = el('g', {}, parent);
  el('circle', { cy: -16, r: 24, fill: 'transparent' }, group);
  el('path', { d: 'M 0 0 V -34', stroke: INK.cream, 'stroke-width': 4, 'stroke-linecap': 'round' }, group);
  el('path', { d: 'M 1 -34 L 26 -26 L 1 -17 Z', fill: ink, stroke: INK.midnight, 'stroke-width': 2.5, 'stroke-linejoin': 'round' }, group);
  el('circle', { r: 4.5, fill: INK.cream, stroke: INK.midnight, 'stroke-width': 2 }, group);
  return group;
}
const originMark = startMark(INK.coral);
const destinationMark = flag(INK.coral);
let pairMarks = [];   // the starts and flags of the chosen pair's trips: [mark, node, 'start' or 'flag']

// Cars: one on our trip, and one on every way of the chosen pair
const tripCar = { body: toyCar(INK.coral), points: [], clock: 0 };
let pairCars = [];

// ── The worker ──
const worker = new Worker('app-worker.js', { type: 'module' });
worker.onmessage = ({ data }) => {
  if (data.type === 'network') onNetwork(data.network);
  if (data.type === 'progress') {
    const percent = Math.round(100 * data.share);
    if (data.task === 'paths') $('pathsStatus').textContent = `Computing shortest routes… ${percent}%`;
    else $('pairsStatus').textContent = `Finding pairs… ${percent}%`;
  }
  if (data.type === 'paths') onPaths(data);
  if (data.type === 'pairs') onPairs(data);
  if (data.type === 'subPaths') onSubPaths(data);
};

async function start() {
  plate = await (await fetch('city-night.json')).json();
  image.setAttribute('href', 'city-night.jpg');
  image.setAttribute('width', plate.size);
  image.setAttribute('height', plate.size);
  // the circle of the network, a little more
  const margin = plate.size * (1 - 2 * plate.radius / plate.metresAcross) / 2 * 0.6;
  setView({ x: margin, y: margin, width: plate.size - 2 * margin, height: plate.size - 2 * margin });
  worker.postMessage({ type: 'load', csvUrl: 'city-network.csv' });
}

function onNetwork(data) {
  network = data;
  const k = plate.size / plate.metresAcross;
  at = Array.from({ length: network.nodeCount }, (_, node) => [
    plate.size / 2 + (network.nodeX[node] - plate.centre[0]) * k,
    plate.size / 2 - (network.nodeY[node] - plate.centre[1]) * k]);
  $('size').textContent = `${network.nodeCount.toLocaleString('en')} junctions · ${(network.edgeCount / 2).toLocaleString('en')} street segments`;
  origin = nearestNode(plate.size * 0.36, plate.size * 0.40);
  destination = nearestNode(plate.size * 0.62, plate.size * 0.63);
  placeMarks();
  askPaths();
}

// ── Weights and paths ──
function weights() {
  const angles = Number($('angle').value), length = Number($('length').value);
  // in the units of the library: radians + lengthWeight × metres (as AngularPaths.cs)
  return { angles, length, angleWeight: angles, lengthWeight: length * Math.PI / network.longest };
}
function showWeights() {
  $('angleValue').textContent = Number($('angle').value).toFixed(1);
  $('lengthValue').textContent = Number($('length').value).toFixed(1);
}
function askPaths() {
  if (!network) return;
  const w = weights();
  if (w.angles === 0 && w.length === 0) { $('pathsStatus').textContent = 'At least one weight must be above zero.'; return; }
  if (pathsBusy) { pathsWanted = true; return; }   // one at a time: the latest weights go next
  pathsBusy = true;
  weightsId++;
  paths = null;
  forgetPairs();
  $('findPairs').disabled = true;
  worker.postMessage({ type: 'paths', id: weightsId, angleWeight: w.angleWeight, lengthWeight: w.lengthWeight });
}
function onPaths(data) {
  pathsBusy = false;
  if (pathsWanted) { pathsWanted = false; askPaths(); return; }
  paths = data;
  $('pathsStatus').textContent = '';
  $('findPairs').disabled = pairsBusy;
  updateRoute();
}
for (const id of ['angle', 'length']) {
  $(id).addEventListener('input', showWeights);
  $(id).addEventListener('change', askPaths);
}
showWeights();

/** The route as nodes: walk the next-matrix from origin to destination. */
function routeNodes(from, to) {
  const n = network.nodeCount;
  if (from === to) return [from];
  let edge = paths.startEdge[from * n + to];
  if (edge < 0) return [];
  const nodes = [from];
  while (edge >= 0) { nodes.push(network.endNode[edge]); edge = paths.nextEdge[edge * n + to]; }
  return nodes;
}
function updateRoute() {
  if (!paths) return;
  route = routeNodes(origin, destination);
  const points = route.map(node => at[node]);
  routeUnder.setAttribute('d', points.length > 1 ? pathD(points) : '');
  routeLine.setAttribute('d', points.length > 1 ? pathD(points) : '');
  tripCar.points = points;
  tripCar.clock = 0;

  // metres and degrees of turning, from the network's own coordinates
  let metres = 0, degrees = 0;
  for (let i = 1; i < route.length; i++) {
    const [ax, ay] = [network.nodeX[route[i - 1]], network.nodeY[route[i - 1]]];
    const [bx, by] = [network.nodeX[route[i]], network.nodeY[route[i]]];
    metres += Math.hypot(bx - ax, by - ay);
    if (i + 1 < route.length) {
      const [cx, cy] = [network.nodeX[route[i + 1]], network.nodeY[route[i + 1]]];
      const dot = ((bx - ax) * (cx - bx) + (by - ay) * (cy - by)) / (Math.hypot(bx - ax, by - ay) * Math.hypot(cx - bx, cy - by));
      degrees += Math.acos(Math.max(-1, Math.min(1, dot))) * 180 / Math.PI;
    }
  }
  $('tripKm').textContent = (metres / 1000).toFixed(1);
  $('tripTurns').textContent = Math.round(degrees);
}

// ── Pairs and bubbles ──
$('findPairs').addEventListener('click', () => {
  if (!paths || pairsBusy) return;
  pairsBusy = true;
  $('findPairs').disabled = true;
  forgetPairs();
  worker.postMessage({ type: 'pairs', id: weightsId });
});
function forgetPairs() {
  $('pairsResult').hidden = true;
  $('pairsStatus').textContent = '';
  showPair(null, []);
}
function onPairs(data) {
  pairsBusy = false;
  $('findPairs').disabled = !paths;
  if (data.id !== weightsId) { $('pairsStatus').textContent = 'The weights have changed: run it again.'; return; }
  $('pairsStatus').textContent = '';
  const n = network.nodeCount;
  $('pairsTotal').textContent = data.total.toLocaleString('en');
  // each pair counted once for both directions, so out of n (n - 1) / 2
  $('pairsShare').textContent = `pairs with several ways · ${(100 * data.total / (n * (n - 1) / 2)).toFixed(2)}% of all pairs`;
  $('bubbles').textContent = data.bubbles.toLocaleString('en');
  $('superbubbles').textContent = data.superbubbles.toLocaleString('en');
  $('chains').textContent = data.chains.toLocaleString('en');
  fillList($('mostSubPaths'), data.mostSubPaths, pair => `${pair.subPathCount} ways`);
  fillList($('longestChains'), data.longestChains, pair => `${pair.bubbleCount} bubble${pair.bubbleCount > 1 ? 's' : ''} · ${pair.subPathCount} ways`);
  $('pairsResult').hidden = false;
}
function fillList(list, pairs, describe) {
  list.replaceChildren();
  for (const pair of pairs) {
    const item = document.createElement('li');
    item.textContent = `${pair.subNodeStart} → ${pair.subNodeDest}: ${describe(pair)}`;
    item.onclick = () => {
      const again = item.classList.contains('chosen');   // a second click puts the pair away
      document.querySelectorAll('ol li.chosen').forEach(other => other.classList.remove('chosen'));
      if (again) { showPair(null, []); return; }
      item.classList.add('chosen');
      worker.postMessage({ type: 'subPaths', id: weightsId, pair });
    };
    list.appendChild(item);
  }
}
function onSubPaths(data) {
  if (data.id !== weightsId) return;
  showPair(data.pair, data.ways);
  // bring the pair and its trips into view
  const points = data.ways.flatMap(way => way.trip).map(node => at[node]);
  const xs = points.map(p => p[0]), ys = points.map(p => p[1]);
  const size = Math.max(Math.max(...xs) - Math.min(...xs), Math.max(...ys) - Math.min(...ys)) * 1.5 + 80;
  setView({ x: (Math.min(...xs) + Math.max(...xs) - size) / 2, y: (Math.min(...ys) + Math.max(...ys) - size) / 2, width: size, height: size });
}
/**
 * The ways of the chosen pair, each in its own warm ink, and for each a real trip along it: its start,
 * its flag and a car that drives it whole. The way itself is drawn thick, the rest of the trip thin.
 */
function showPair(pair, ways) {
  pairLayer.replaceChildren();
  for (const car of pairCars) car.body.remove();
  for (const [mark] of pairMarks) mark.remove();
  pairCars = [];
  pairMarks = [];
  // while a pair is shown, our own trip steps back
  for (const layer of [routeLayer, originMark, destinationMark]) layer.setAttribute('opacity', pair ? 0.3 : 1);
  tripCar.body.style.display = pair ? 'none' : '';
  if (!pair) return;
  const line = (points, ink, width, opacity, dashes = 'none') => el('path', { d: pathD(points), fill: 'none', stroke: ink, 'stroke-width': width,
    'stroke-linecap': 'round', 'stroke-linejoin': 'round', 'vector-effect': 'non-scaling-stroke', 'stroke-opacity': opacity, 'stroke-dasharray': dashes }, pairLayer);
  ways.forEach((way, i) => {
    const ink = WARM[i % WARM.length];
    const trip = way.trip.map(node => at[node]);
    const first = way.trip.indexOf(pair.subNodeStart);
    const last = way.trip.indexOf(pair.subNodeDest, first);
    // the rest of the global trip, before the pair and after it: dotted
    if (first > 0) line(trip.slice(0, first + 1), ink, 3, 0.85, '0.5 7');
    if (last < trip.length - 1) line(trip.slice(last), ink, 3, 0.85, '0.5 7');
    line(way.nodes.map(node => at[node]), ink, 4.5, 0.95);                            // the way itself
    pairMarks.push([startMark(ink), way.trip[0], 'start'], [flag(ink), way.trip[way.trip.length - 1], 'flag']);
    pairCars.push({ body: toyCar(ink), points: trip, clock: -0.5 * i });
  });
  placeMarks();
  for (const node of [pair.subNodeStart, pair.subNodeDest])
    el('circle', { cx: at[node][0], cy: at[node][1], r: 7, fill: INK.midnight, 'fill-opacity': 0.6, stroke: INK.cream, 'stroke-width': 3, 'vector-effect': 'non-scaling-stroke' }, pairLayer);
}

// ── View: zoom and pan ──
function setView(next) {
  view = next;
  svg.setAttribute('viewBox', `${view.x} ${view.y} ${view.width} ${view.height}`);
  placeMarks();
}
/** Picture units per screen pixel: marks and cars keep their size on screen at any zoom. */
function unitsPerPixel() {
  const box = svg.getBoundingClientRect();
  return Math.max(view.width / box.width, view.height / box.height) || 1;
}
function toPicture(event) {
  const point = svg.createSVGPoint();
  point.x = event.clientX; point.y = event.clientY;
  return point.matrixTransform(svg.getScreenCTM().inverse());
}
svg.addEventListener('wheel', event => {
  event.preventDefault();
  const p = toPicture(event), factor = Math.exp(event.deltaY * 0.0015);
  const width = Math.min(plate.size * 1.2, Math.max(150, view.width * factor));
  const scale = width / view.width;
  setView({ x: p.x - (p.x - view.x) * scale, y: p.y - (p.y - view.y) * scale, width, height: view.height * scale });
}, { passive: false });

let dragging = null;   // 'origin', 'destination' or { pan from }
originMark.addEventListener('pointerdown', event => { dragging = 'origin'; event.stopPropagation(); });
destinationMark.addEventListener('pointerdown', event => { dragging = 'destination'; event.stopPropagation(); });
svg.addEventListener('pointerdown', event => {
  if (!dragging) { dragging = { x: event.clientX, y: event.clientY, view }; svg.classList.add('panning'); }
  svg.setPointerCapture(event.pointerId);
});
svg.addEventListener('pointermove', event => {
  if (!dragging || !network) return;
  if (dragging === 'origin' || dragging === 'destination') {
    const p = toPicture(event), node = nearestNode(p.x, p.y);
    if (dragging === 'origin' && node !== origin) { origin = node; placeMarks(); updateRoute(); }
    if (dragging === 'destination' && node !== destination) { destination = node; placeMarks(); updateRoute(); }
    return;
  }
  const k = unitsPerPixel();
  setView({ ...dragging.view, x: dragging.view.x - (event.clientX - dragging.x) * k, y: dragging.view.y - (event.clientY - dragging.y) * k });
});
svg.addEventListener('pointerup', () => { dragging = null; svg.classList.remove('panning'); });

function nearestNode(x, y) {
  let best = 0, bestDistance = Infinity;
  at.forEach(([nx, ny], node) => {
    const distance = (nx - x) ** 2 + (ny - y) ** 2;
    if (distance < bestDistance) { bestDistance = distance; best = node; }
  });
  return best;
}
function placeMarks() {
  if (!at.length || !view) return;
  const k = unitsPerPixel();
  originMark.setAttribute('transform', `translate(${at[origin][0]} ${at[origin][1]}) scale(${k})`);
  destinationMark.setAttribute('transform', `translate(${at[destination][0]} ${at[destination][1]}) scale(${k})`);
  // Starts (or flags) of several trips at one junction stand side by side, 22 screen pixels apart
  const groups = new Map();
  for (const entry of pairMarks) {
    const key = entry[2] + ' ' + entry[1];   // kind and node
    if (!groups.has(key)) groups.set(key, []);
    groups.get(key).push(entry);
  }
  for (const group of groups.values())
    group.forEach(([mark, node], i) => {
      const shift = (i - (group.length - 1) / 2) * 22 * k;
      mark.setAttribute('transform', `translate(${at[node][0] + shift} ${at[node][1]}) scale(${k})`);
    });
}
window.addEventListener('resize', placeMarks);

// ── Cars ──
function pointAlong(points, distance) {
  for (let i = 1; i < points.length; i++) {
    const [ax, ay] = points[i - 1], [bx, by] = points[i];
    const length = Math.hypot(bx - ax, by - ay);
    if (distance <= length || i === points.length - 1) {
      const share = length > 0 ? Math.min(1, distance / length) : 0;
      return { x: ax + (bx - ax) * share, y: ay + (by - ay) * share, angle: Math.atan2(by - ay, bx - ax) * 180 / Math.PI };
    }
    distance -= length;
  }
  return null;
}
function moveCar(car, seconds) {
  if (car.points.length < 2) { car.body.setAttribute('visibility', 'hidden'); return; }
  car.clock += seconds;
  let total = 0;
  for (let i = 1; i < car.points.length; i++) total += Math.hypot(car.points[i][0] - car.points[i - 1][0], car.points[i][1] - car.points[i - 1][1]);
  const speed = SPEED * plate.size;
  if (car.clock > total / speed + PAUSE) car.clock = 0;
  const p = pointAlong(car.points, Math.max(0, car.clock) * speed);
  car.body.setAttribute('visibility', car.clock < 0 ? 'hidden' : 'visible');
  if (p) car.body.setAttribute('transform', `translate(${p.x.toFixed(1)} ${p.y.toFixed(1)}) rotate(${p.angle.toFixed(1)}) scale(${(0.6 * unitsPerPixel()).toFixed(3)})`);
}
let last = performance.now();
function tick(now) {
  const seconds = Math.min(0.1, (now - last) / 1000);
  last = now;
  if (plate) { moveCar(tripCar, seconds); for (const car of pairCars) moveCar(car, seconds); }
  requestAnimationFrame(tick);
}
requestAnimationFrame(tick);

start();
