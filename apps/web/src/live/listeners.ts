export type Listener<T> = (value: T) => void;

/** Map<key, Set<listener>>: messages reach only the code that asked for that key, without touching React state. */
export class ListenerRegistry<T> {
  private readonly byKey = new Map<string, Set<Listener<T>>>();

  add(key: string, listener: Listener<T>): () => void {
    let set = this.byKey.get(key);
    if (!set) {
      set = new Set();
      this.byKey.set(key, set);
    }
    set.add(listener);
    return () => {
      set.delete(listener);
      if (set.size === 0 && this.byKey.get(key) === set) this.byKey.delete(key);
    };
  }

  emit(key: string, value: T): void {
    const set = this.byKey.get(key);
    if (!set) return;
    for (const listener of set) listener(value);
  }

  has(key: string): boolean {
    return this.byKey.has(key);
  }
}

/** Collects keys changed during a frame and flushes them once per animation frame. */
export class FrameBatcher {
  private readonly pending = new Set<string>();
  private frame: number | null = null;

  constructor(private readonly flush: (keys: ReadonlySet<string>) => void) {}

  schedule(key: string): void {
    this.pending.add(key);
    this.frame ??= requestAnimationFrame(this.run);
  }

  private readonly run = () => {
    this.frame = null;
    const keys = new Set(this.pending);
    this.pending.clear();
    this.flush(keys);
  };
}
