import { useEffect } from 'react';
import { z } from 'zod';
import { apiRequest } from '../api/client';

/** plan-07 §2: a quarter of clicks are timed to the next painted frame and sent in batches; numbers only. */
export const SAMPLE_RATE = 0.25;
export const FLUSH_INTERVAL_MS = 30_000;
export const MAX_BATCH = 50;

export interface SamplerDeps {
  random: () => number;
  afterNextPaint: (callback: () => void) => void;
  now: () => number;
  send: (samples: number[]) => void;
}

export function createClickToPaintSampler(deps: SamplerDeps) {
  let samples: number[] = [];

  function flush(): void {
    if (samples.length === 0) return;
    deps.send(samples);
    samples = [];
  }

  function onPointerDown(startedAt: number): void {
    if (deps.random() >= SAMPLE_RATE) return;
    deps.afterNextPaint(() => {
      samples.push(Math.round(deps.now() - startedAt));
      if (samples.length >= MAX_BATCH) flush();
    });
  }

  return { onPointerDown, flush };
}

function afterNextPaint(callback: () => void): void {
  // rAF runs before the frame is painted; the task queued from it runs once that frame is out.
  requestAnimationFrame(() => setTimeout(callback, 0));
}

function send(clickToPaintMs: number[]): void {
  // Telemetry is best effort: a failed batch (offline, rate limited) is dropped rather than retried.
  apiRequest('/api/telemetry', z.undefined(), {
    method: 'POST',
    body: { clickToPaintMs },
    keepalive: true,
  }).catch(() => undefined);
}

export function useClickToPaint(): void {
  useEffect(() => {
    const sampler = createClickToPaintSampler({
      random: Math.random,
      afterNextPaint,
      now: () => performance.now(),
      send,
    });
    const onPointerDown = (event: PointerEvent) => {
      sampler.onPointerDown(event.timeStamp);
    };
    const onHidden = () => {
      if (document.visibilityState === 'hidden') sampler.flush();
    };
    window.addEventListener('pointerdown', onPointerDown, { capture: true, passive: true });
    document.addEventListener('visibilitychange', onHidden);
    const timer = window.setInterval(sampler.flush, FLUSH_INTERVAL_MS);
    return () => {
      window.removeEventListener('pointerdown', onPointerDown, { capture: true });
      document.removeEventListener('visibilitychange', onHidden);
      window.clearInterval(timer);
      sampler.flush();
    };
  }, []);
}
