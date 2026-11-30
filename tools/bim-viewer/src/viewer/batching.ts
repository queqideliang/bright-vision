/** Shared placement-grouping policy for actual rendering and admission estimates. */
export const MIN_SHARED_INSTANCES = 4;
interface Point { x: number; y: number; z: number }
export function renderCellSize(boundsDiagonal: number, placements: number): number {
  const divisions = Math.min(8, Math.max(1, Math.ceil(Math.cbrt(placements / 512))));
  return Math.max(boundsDiagonal / divisions, 0.001);
}
export function renderRegionKey(position: Point, center: Point, minimum: Point, cellSize: number, bucketPlacements: number): string {
  return bucketPlacements < 64 ? 'all' : [position.x - center.x - minimum.x, position.y - center.y - minimum.y, position.z - center.z - minimum.z]
    .map(value => Math.floor(value / cellSize)).join(':');
}
