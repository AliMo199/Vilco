import { describe, expect, it } from "vitest";
import { toBounds, toPixels } from "./ScreenReview";

const screen = { width: 1366, height: 768 };
const measured = { x: 0.12345, y: 0.23456, width: 0.34567, height: 0.04321 };

describe("element geometry", () => {
  it("returns the exact measurement when the pixels were not changed", () => {
    expect(toBounds(toPixels(measured, screen), measured, screen)).toBe(measured);
  });

  it("converts edited pixels to fractions", () => {
    const box = { left: 683, top: 192, width: 1366 / 2, height: 384 };
    expect(toBounds(box, measured, screen)).toEqual({ x: 0.5, y: 0.25, width: 0.5, height: 0.5 });
  });
});
