/** Keep both sidebars usable while reserving room for the workflow canvas. */
export function clampPanelWidth(requested: number, container: number, other: number, minimum: number, maximum: number): number {
  return Math.max(minimum, Math.min(requested, maximum, container - other - 276));
}
