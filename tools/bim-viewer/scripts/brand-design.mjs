// BRIGHT VISION architectural aperture identity. Coordinates use a 32-unit grid.
// This source generates SVG, Windows ICO and the dependency-free Revit rasterizer.
export const palette = { navy: '#082B50', blue: '#087EF5', cyan: '#08B7C9', pale: '#E8F3FF', white: '#FFFFFF' };
const { navy, blue, cyan, pale, white } = palette;
const p = (color, points) => ({ kind: 'polygon', color, data: points.flat() });
const l = (color, width, points) => ({ kind: 'line', color, width, data: points.flat() });
const c = (color, x, y, radius) => ({ kind: 'circle', color, data: [x, y, radius] });
const r = (color, x, y, width, height, radius = 0) => ({ kind: 'rect', color, data: [x, y, width, height, radius] });
const ring = (color, x, y, radius, width) => ({ kind: 'ring', color, width, data: [x, y, radius] });
const outline = (fill, points, width = 1.7) => [p(fill, points), l(navy, width, [...points, points[0]])];
function arc(color, width, x, y, radius, start, end) {
  const points = Array.from({ length: 49 }, (_, index) => {
    const angle = (start + (end - start) * index / 48) * Math.PI / 180;
    return [x + radius * Math.cos(angle), y + radius * Math.sin(angle)];
  });
  return l(color, width, points);
}
function mark(stem = navy, top = blue, bottom = cyan) {
  return [
    p(stem, [[5.8, 8.2], [12.4, 4.9], [12.4, 27.1], [5.8, 23.8]]),
    p(top, [[14, 4.8], [14.7, 4.5], [25.2, 9.2], [26.2, 10.2], [26.2, 14.1], [25.3, 15.3], [23.7, 16.2], [14, 11.9]]),
    p(bottom, [[14, 20.2], [24.3, 15.9], [25.7, 17], [26.2, 18], [26.2, 22], [25.4, 22.9], [14, 28]]),
    p(stem, [[16, 14.1], [21.3, 16.5], [16, 18.8]])
  ];
}
export const symbols = {
  app: [r(navy, 1, 1, 30, 30, 7), ...mark(white)],
  mark: mark(),
  mono: mark('#111111', '#111111', '#111111'),
  export: [
    ...outline(white, [[4, 9], [13, 4.5], [22, 9], [13, 13.5]]),
    ...outline(pale, [[4, 9], [13, 13.5], [13, 26.5], [4, 22]]),
    ...outline('#D3E9FF', [[13, 13.5], [22, 9], [22, 17], [13, 21.5]]),
    r(white, 15.2, 18.6, 14.5, 6.8, 1),
    p(blue, [[16, 20.4], [24, 20.4], [24, 16.8], [30, 22], [24, 27.2], [24, 23.6], [16, 23.6]])
  ],
  quantities: [
    r(navy, 3, 4.5, 25, 21, 2), r(white, 4.8, 6.3, 21.4, 17.4, .5),
    r(pale, 4.8, 6.3, 21.4, 4.5),
    l(navy, 1.6, [[4, 11.3], [27, 11.3]]), l(navy, 1.5, [[4, 17], [27, 17]]),
    l(navy, 1.5, [[11, 6], [11, 24]]), l(navy, 1.5, [[19, 6], [19, 24]]),
    r(white, 10, 20, 20, 10, 1.5), r(blue, 11, 21, 19, 8.5, 1.3), r(white, 12.8, 22.8, 15.4, 4.9, .2),
    l(blue, 1.1, [[16, 22.6], [16, 25.6]]), l(blue, 1.1, [[20.5, 22.6], [20.5, 24.6]]), l(blue, 1.1, [[25, 22.6], [25, 25.6]])
  ],
  wall: [
    ...outline(pale, [[4, 12], [24, 3.8], [28, 6], [8, 14.3]]),
    ...outline(white, [[4, 12], [8, 14.3], [8, 29], [4, 26.8]]),
    ...outline('#D3E9FF', [[8, 14.3], [28, 6], [28, 21.8], [21, 24.7], [21, 16.5], [15.5, 18.8], [15.5, 27], [8, 29]]),
    l(blue, 1.8, [[15.5, 27], [15.5, 18.8], [21, 16.5], [21, 24.7]])
  ],
  joins: [
    ...outline(pale, [[3, 12], [18, 4], [29, 10.5], [25, 12.8], [17.8, 8.5], [7, 14.3]]),
    ...outline('#D3E9FF', [[3, 12], [7, 14.3], [7, 28], [3, 25.8]]),
    ...outline(white, [[7, 14.3], [17.8, 8.5], [17.8, 22.2], [7, 28]]),
    ...outline(pale, [[17.8, 8.5], [25, 12.8], [25, 26.5], [17.8, 22.2]]),
    ...outline('#D3E9FF', [[25, 12.8], [29, 10.5], [29, 24.2], [25, 26.5]]),
    l(blue, 2.4, [[17.8, 9.5], [17.8, 22.2]]), c(cyan, 17.8, 22.2, 1.65)
  ],
  updates: [arc(navy, 2.8, 16, 16, 10.7, 151, 397), arc(blue, 2.8, 16, 16, 10.7, -29, 102),
    p(blue, [[25, 3.5], [28.8, 13], [19, 10.5]]), p(navy, [[7, 28.5], [3.2, 19], [13, 21.5]])],
  help: [
    ...outline(white, [[3.5, 7.5], [6.5, 7.5], [6.5, 5], [12, 5.5], [16, 8], [20, 5.5], [25.5, 5], [25.5, 7.5], [28.5, 7.5], [28.5, 26], [21.5, 25.3], [16, 27], [10.5, 25.3], [3.5, 26]]),
    ...outline(pale, [[6.5, 5], [12, 5.5], [16, 8], [16, 25], [12, 22.5], [6.5, 22]]),
    l(navy, 1.7, [[16, 25], [20, 22.5], [25.5, 22], [25.5, 5]]),
    l(blue, 1.6, [[19, 12.5], [23, 11.3]]), l(blue, 1.6, [[19, 16], [23, 14.8]]), l(blue, 1.6, [[19, 19.5], [23, 18.3]])
  ],
  about: [c(white, 16, 16, 11.6), ring(navy, 16, 16, 11.6, 2.1), c(blue, 16, 10.3, 1.7), r(blue, 14.6, 14.5, 2.8, 9, .7)]
};
export const functionalIcons = [
  ['export', '本地导出', '模型 ZIP', '立方体与向外箭头'], ['quantities', '土建原始量', '工作台', '量表与标尺'],
  ['wall', '墙体试算', '与台账', '有洞口的墙体'], ['joins', '墙体交接', '体积核算', '相交墙与交接线'],
  ['updates', '检查', '更新', '循环更新箭头'], ['help', '功能介绍', '使用指南', '展开的使用手册'], ['about', '关于', 'BV', '信息符号']
];
export function svgBody(shapes) {
  return shapes.map(s => {
    const d = s.data;
    if (s.kind === 'polygon' || s.kind === 'line') {
      const points = Array.from({ length: d.length / 2 }, (_, i) => `${d[i * 2]},${d[i * 2 + 1]}`).join(' ');
      return s.kind === 'polygon' ? `<polygon fill="${s.color}" points="${points}"/>` : `<polyline fill="none" stroke="${s.color}" stroke-width="${s.width}" stroke-linejoin="round" stroke-linecap="round" points="${points}"/>`;
    }
    if (s.kind === 'rect') return `<rect x="${d[0]}" y="${d[1]}" width="${d[2]}" height="${d[3]}" rx="${d[4]}" fill="${s.color}"/>`;
    return `<circle cx="${d[0]}" cy="${d[1]}" r="${d[2]}" ${s.kind === 'ring' ? `fill="none" stroke="${s.color}" stroke-width="${s.width}"` : `fill="${s.color}"`}/>`;
  }).join('');
}
export const svg = (name, size = 256) => `<svg xmlns="http://www.w3.org/2000/svg" width="${size}" height="${size}" viewBox="0 0 32 32">${svgBody(symbols[name])}</svg>\n`;
function distance(x, y, ax, ay, bx, by) {
  const dx = bx - ax, dy = by - ay, t = Math.max(0, Math.min(1, ((x - ax) * dx + (y - ay) * dy) / (dx * dx + dy * dy || 1)));
  return Math.hypot(x - ax - t * dx, y - ay - t * dy);
}
function contains(s, x, y) {
  const d = s.data;
  if (s.kind === 'line') {
    for (let i = 2; i < d.length; i += 2) if (distance(x, y, d[i - 2], d[i - 1], d[i], d[i + 1]) <= s.width / 2) return true;
    return false;
  }
  if (s.kind === 'circle' || s.kind === 'ring') {
    const radius = Math.hypot(x - d[0], y - d[1]);
    return s.kind === 'circle' ? radius <= d[2] : Math.abs(radius - d[2]) <= s.width / 2;
  }
  if (s.kind === 'rect') {
    if (x < d[0] || y < d[1] || x > d[0] + d[2] || y > d[1] + d[3]) return false;
    const dx = Math.max(d[0] + d[4] - x, 0, x - d[0] - d[2] + d[4]), dy = Math.max(d[1] + d[4] - y, 0, y - d[1] - d[3] + d[4]);
    return dx * dx + dy * dy <= d[4] * d[4];
  }
  let inside = false;
  for (let i = 0, j = d.length - 2; i < d.length; j = i, i += 2)
    if ((d[i + 1] > y) !== (d[j + 1] > y) && x < (d[j] - d[i]) * (y - d[i + 1]) / (d[j + 1] - d[i + 1]) + d[i]) inside = !inside;
  return inside;
}
export function createPixels(name, size) {
  if (!symbols[name] || !Number.isInteger(size) || size < 16 || size > 1024) throw new Error('Invalid BRIGHT VISION symbol or size.');
  const shapes = symbols[name].map(s => ({ ...s, rgb: s.color.slice(1).match(/../g).map(v => parseInt(v, 16)) }));
  const pixels = Buffer.alloc(size * size * 4), samples = size > 256 ? 2 : 4;
  for (let y = 0; y < size; y++) for (let x = 0; x < size; x++) {
    let red = 0, green = 0, blue = 0, covered = 0;
    for (let sy = 0; sy < samples; sy++) for (let sx = 0; sx < samples; sx++) {
      const px = (x + (sx + .5) / samples) * 32 / size, py = (y + (sy + .5) / samples) * 32 / size;
      for (let i = shapes.length - 1; i >= 0; i--) if (contains(shapes[i], px, py)) {
        red += shapes[i].rgb[0]; green += shapes[i].rgb[1]; blue += shapes[i].rgb[2]; covered++; break;
      }
    }
    if (covered) {
      const offset = (y * size + x) * 4;
      pixels[offset] = Math.floor(red / covered); pixels[offset + 1] = Math.floor(green / covered); pixels[offset + 2] = Math.floor(blue / covered); pixels[offset + 3] = Math.floor(255 * covered / (samples * samples));
    }
  }
  return pixels;
}
