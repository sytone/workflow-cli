import { describe, expect, it } from 'vitest';
import { clampPanelWidth } from './panels';

describe('sidebar resizing', () => {
  it('respects the panel limits and reserves space for the canvas and handles', () => {
    expect(clampPanelWidth(100, 1400, 340, 200, 600)).toBe(200);
    expect(clampPanelWidth(900, 1400, 340, 200, 600)).toBe(600);
    expect(clampPanelWidth(600, 1000, 340, 200, 600)).toBe(384);
    expect(clampPanelWidth(310, 1400, 340, 200, 600)).toBe(310);
  });
});
