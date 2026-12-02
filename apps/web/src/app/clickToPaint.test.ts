import { describe, expect, it } from 'vitest';
import { createClickToPaintSampler, MAX_BATCH, SAMPLE_RATE } from './clickToPaint';

function setup(randomValue: number) {
  const sent: number[][] = [];
  const pending: (() => void)[] = [];
  let clock = 0;
  const sampler = createClickToPaintSampler({
    random: () => randomValue,
    afterNextPaint: (callback) => pending.push(callback),
    now: () => clock,
    send: (samples) => sent.push(samples),
  });
  const paint = (at: number) => {
    clock = at;
    pending.splice(0).forEach((callback) => {
      callback();
    });
  };
  return { sampler, sent, paint };
}

describe('click-to-paint sampler', () => {
  it('times a sampled click to the next paint and sends it on flush', () => {
    const { sampler, sent, paint } = setup(0);
    sampler.onPointerDown(100);
    paint(142.4);
    sampler.flush();
    expect(sent).toEqual([[42]]);
  });

  it('skips clicks outside the sample', () => {
    const { sampler, sent, paint } = setup(SAMPLE_RATE);
    sampler.onPointerDown(100);
    paint(150);
    sampler.flush();
    expect(sent).toEqual([]);
  });

  it('sends a full batch without waiting for the timer', () => {
    const { sampler, sent, paint } = setup(0);
    for (let i = 0; i < MAX_BATCH; i++) sampler.onPointerDown(0);
    paint(10);
    expect(sent).toHaveLength(1);
    expect(sent[0]).toHaveLength(MAX_BATCH);
  });
});
