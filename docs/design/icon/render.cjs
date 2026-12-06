// Renders SVG masters to PNG at exact pixel sizes with resvg.
// Usage: node render.cjs <resvg module dir> <jobs.json>
// jobs.json: [{ "svg": "<path>", "out": "<path>", "size": 16 }]
const fs = require('fs');
const path = require('path');
const { Resvg } = require(path.join(process.argv[2], '@resvg', 'resvg-js'));

for (const job of JSON.parse(fs.readFileSync(process.argv[3], 'utf8'))) {
  const svg = fs.readFileSync(job.svg, 'utf8');
  const png = new Resvg(svg, { fitTo: { mode: 'width', value: job.size } }).render().asPng();
  fs.writeFileSync(job.out, png);
}
