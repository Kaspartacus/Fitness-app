export function nearestPointIndex(series, clientX, clientY) {
    const buttons = series.querySelectorAll(".strength-progression-point");
    let closestIndex = -1;
    let closestDistance = Infinity;

    for (const [index, point] of buttons.entries()) {
        const { left, top, width, height } = point.getBoundingClientRect();
        const dx = left + width / 2 - clientX;
        const dy = top + height / 2 - clientY;
        const distance = dx * dx + dy * dy;
        const radius = Math.min(width, height) / 2;
        if (distance <= radius * radius && distance < closestDistance) {
            closestIndex = index;
            closestDistance = distance;
        }
    }

    return closestIndex;
}
