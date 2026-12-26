// Optional artwork build. Node.js + @resvg/resvg-js 2.6.2. No runtime dependency.
const { Resvg } = require('@resvg/resvg-js');
const fs = require('node:fs');
const path = require('node:path');
const dest = path.resolve(__dirname, '../Desktop48.Avalonia/Assets');
const svg = fs.readFileSync(path.resolve(__dirname, 'Desktop48.svg'), 'utf8');
function png(value) {
    // Below 40 px there is no room for a wordmark. Keep the numerals legible.
    const art = value >= 40 ? svg : svg.replace(/<text .+?<\/text>/, '')
        .replace('translate(111 39) scale(.665 .755)', 'translate(106 37) scale(.677 .86)');
    return new Resvg(art, { fitTo: { mode: 'width', value } }).render().asPng();
}
const sizes = [16, 20, 24, 28, 32, 40, 48, 64, 80, 96, 128, 256];
const directory = Buffer.alloc(6 + 16 * sizes.length);
directory.writeUInt16LE(1, 2);
directory.writeUInt16LE(sizes.length, 4);
let offset = directory.length;
const payloads = sizes.map((size, n) => {
    const image = png(size);
    const p = 6 + 16 * n;
    directory[p] = directory[p + 1] = size % 256;
    directory.writeUInt16LE(1, p + 4);
    directory.writeUInt16LE(32, p + 6);
    directory.writeUInt32LE(image.length, p + 8);
    directory.writeUInt32LE(offset, p + 12);
    offset += image.length;
    return image;
});
fs.writeFileSync(path.join(dest, 'icon.ico'), Buffer.concat([directory, ...payloads]));
fs.writeFileSync(path.join(dest, 'icon.png'), png(256));
