const maxSourceBytes = 8 * 1024 * 1024;
const maxPhotoBytes = 1024 * 1024;
const maxSide = 512;
const pngSignature = new Uint8Array([137, 80, 78, 71, 13, 10, 26, 10]);

export async function preparePhoto(input) {
    const file = input.files[0];
    input.value = '';
    if (!file || file.size > maxSourceBytes) return null;

    try {
        const dimensions = imageDimensions(new DataView(await file.arrayBuffer()));
        if (!dimensions || !isBoundedImage(...dimensions)) return null;

        const bitmap = await createImageBitmap(file);
        const canvas = document.createElement('canvas');
        try {
            if (!isBoundedImage(bitmap.width, bitmap.height)) return null;
            const scale = Math.min(1, maxSide / Math.max(bitmap.width, bitmap.height));
            canvas.width = Math.max(1, Math.round(bitmap.width * scale));
            canvas.height = Math.max(1, Math.round(bitmap.height * scale));
            const context = canvas.getContext('2d', { alpha: false });
            context.fillStyle = '#edf2f7';
            context.fillRect(0, 0, canvas.width, canvas.height);
            context.drawImage(bitmap, 0, 0, canvas.width, canvas.height);

            return await encodeOpaquePng(context, canvas.width, canvas.height);
        } finally {
            bitmap.close();
        }
    } catch {
        return null;
    }
}

export function createPhotoUrl(bytes) {
    return URL.createObjectURL(new Blob([bytes], { type: 'image/png' }));
}

function isBoundedImage(width, height) {
    return width > 0 && height > 0 && width <= 8192 && height <= 8192 && width * height <= 32_000_000;
}

function imageDimensions(view) {
    if (view.byteLength < 24) return null;
    if (view.getUint32(0) === 0x89504e47 && view.getUint32(4) === 0x0d0a1a0a &&
        view.getUint32(8) === 13 && view.getUint32(12) === 0x49484452) {
        return [view.getUint32(16), view.getUint32(20)];
    }
    if (view.getUint16(0) === 0xffd8) return jpegDimensions(view);
    if (view.getUint32(0) === 0x52494646 && view.getUint32(8) === 0x57454250) return webpDimensions(view);
    return null;
}

function jpegDimensions(view) {
    let position = 2;
    while (position + 4 <= view.byteLength && view.getUint8(position++) === 0xff) {
        while (position < view.byteLength && view.getUint8(position) === 0xff) position++;
        if (position + 3 > view.byteLength) return null;
        const marker = view.getUint8(position++);
        if (marker === 0xda || marker === 0xd9) return null;
        const length = view.getUint16(position);
        if (length < 2 || position + length > view.byteLength) return null;
        if (marker >= 0xc0 && marker <= 0xcf && ![0xc4, 0xc8, 0xcc].includes(marker) && length >= 8) {
            return [view.getUint16(position + 5), view.getUint16(position + 3)];
        }
        position += length;
    }
    return null;
}

function webpDimensions(view) {
    if (view.getUint32(4, true) !== view.byteLength - 8) return null;
    const type = view.getUint32(12);
    if (type === 0x56503858 && view.byteLength >= 30) {
        const width = view.getUint32(24, true) & 0xffffff;
        const height = view.getUint8(27) | (view.getUint8(28) << 8) | (view.getUint8(29) << 16);
        return [width + 1, height + 1];
    }
    if (type === 0x5650384c && view.byteLength >= 25 && view.getUint8(20) === 0x2f) {
        const dimensions = view.getUint32(21, true);
        return [(dimensions & 0x3fff) + 1, ((dimensions >> 14) & 0x3fff) + 1];
    }
    if (type === 0x56503820 && view.byteLength >= 30) {
        return [view.getUint16(26, true) & 0x3fff, view.getUint16(28, true) & 0x3fff];
    }
    return null;
}

async function encodeOpaquePng(context, width, height) {
    const pixels = context.getImageData(0, 0, width, height).data;
    const rows = new Uint8Array(height * (1 + width * 3));
    let source = 0;
    let target = 0;
    for (let y = 0; y < height; y++) {
        target++; // PNG filter 0, followed by three opaque RGB bytes per pixel.
        for (let x = 0; x < width; x++) {
            rows[target++] = pixels[source++];
            rows[target++] = pixels[source++];
            rows[target++] = pixels[source++];
            source++; // Discard the canvas alpha byte.
        }
    }

    const stream = new Blob([rows]).stream().pipeThrough(new CompressionStream('deflate'));
    const compressed = new Uint8Array(await new Response(stream).arrayBuffer());
    const header = new Uint8Array(13);
    const headerView = new DataView(header.buffer);
    headerView.setUint32(0, width);
    headerView.setUint32(4, height);
    header[8] = 8; // Bits per channel.
    header[9] = 2; // RGB.

    // Write only the three required chunks. No source metadata is copied.
    const pngLength = pngSignature.length + header.length + compressed.length + 3 * 12;
    if (pngLength > maxPhotoBytes) return null;
    const png = new Uint8Array(pngLength);
    png.set(pngSignature);
    const idatOffset = writeChunk(png, pngSignature.length, 0x49484452, header);
    const iendOffset = writeChunk(png, idatOffset, 0x49444154, compressed);
    writeChunk(png, iendOffset, 0x49454e44, new Uint8Array());
    return png;
}

function writeChunk(png, offset, type, data) {
    const view = new DataView(png.buffer);
    view.setUint32(offset, data.length);
    view.setUint32(offset + 4, type);
    png.set(data, offset + 8);
    const checksumOffset = offset + 8 + data.length;
    let crc = 0xffffffff;
    for (let position = offset + 4; position < checksumOffset; position++) {
        crc ^= png[position];
        for (let bit = 0; bit < 8; bit++) {
            crc = (crc >>> 1) ^ ((crc & 1) ? 0xedb88320 : 0);
        }
    }
    view.setUint32(checksumOffset, ~crc);
    return checksumOffset + 4;
}
