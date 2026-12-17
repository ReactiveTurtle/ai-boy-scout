// Bounded, single-flight read cache shared by every caller of its owner.
export class Reads {
  constructor({ concurrency = 1, waiting = 8, ttl = 5000, capacity = 32 } = {}) {
    Object.assign(this, { concurrency, waiting, ttl, capacity });
    this.entries = new Map(); this.queue = []; this.active = 0;
    this.controller = new AbortController();
  }
  get(key, work) {
    if (this.controller.signal.aborted) return Promise.reject(new Error('Плагин отключён.'));
    const old = this.entries.get(key);
    if (old && (old.pending || old.until > Date.now())) return old.promise;
    if (old) this.entries.delete(key);
    if (this.active >= this.concurrency && this.queue.length >= this.waiting)
      return Promise.reject(new Error('Чтение занято. Повторите через несколько секунд.'));
    while (this.entries.size >= this.capacity) {
      const stale = [...this.entries].find(([, entry]) => !entry.pending);
      if (!stale) return Promise.reject(new Error('Лимит чтений. Повторите через несколько секунд.'));
      this.entries.delete(stale[0]);
    }
    let resolve, reject;
    const promise = new Promise((yes, no) => { resolve = yes; reject = no; });
    const entry = { promise, pending: true, until: 0 };
    this.entries.set(key, entry);
    this.queue.push({ key, entry, work, resolve, reject });
    this.pump(); return promise;
  }
  pump() {
    while (!this.controller.signal.aborted && this.active < this.concurrency && this.queue.length) {
      const job = this.queue.shift(); this.active++;
      Promise.resolve().then(() => job.work(this.controller.signal)).then(value => {
        job.entry.pending = false; job.entry.until = Date.now() + this.ttl;
        this.active--; this.pump();
        job.resolve(value);
      }, error => {
        this.entries.delete(job.key); this.active--; this.pump(); job.reject(error);
      });
    }
  }
  close() {
    this.controller.abort();
    for (const job of this.queue.splice(0)) job.reject(new Error('Плагин отключён.'));
    this.entries.clear();
  }
}
