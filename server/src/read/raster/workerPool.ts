/**
 * Nhóm luồng vẽ: số luồng cố định, việc thừa nằm chờ trong hàng đợi.
 */

import { Worker } from 'node:worker_threads';

import type { DrawJob, DrawResult, WorkerReply } from './drawWorker.js';

const WORKER_URL = new URL(
  import.meta.url.endsWith('.ts') ? './drawWorker.ts' : './drawWorker.js',
  import.meta.url,
);

interface Task {
  readonly job: DrawJob;
  readonly resolve: (tiles: DrawResult) => void;
  readonly reject: (error: Error) => void;
}

export class DrawWorkerPool {
  private readonly idle: Worker[] = [];
  private readonly busy = new Map<Worker, Task>();
  private readonly queue: Task[] = [];

  constructor(private readonly size: number) {}

  /** Vẽ một khối ô ở luồng rảnh kế tiếp. */
  draw(job: DrawJob): Promise<DrawResult> {
    return new Promise((resolve, reject) => {
      this.queue.push({ job, resolve, reject });
      this.pump();
    });
  }

  private pump(): void {
    while (this.queue.length > 0) {
      const worker = this.idle.pop() ?? (this.busy.size < this.size ? this.spawn() : undefined);
      if (worker === undefined) return;
      const task = this.queue.shift() as Task;
      this.busy.set(worker, task);
      worker.postMessage(task.job);
    }
  }

  private spawn(): Worker {
    const worker = new Worker(WORKER_URL);
    // Luồng rảnh không được giữ tiến trình sống khi server hay test đã xong.
    worker.unref();
    worker.on('message', (reply: WorkerReply) => {
      const task = this.busy.get(worker);
      this.busy.delete(worker);
      this.idle.push(worker);
      if (reply.ok) task?.resolve(reply.tiles);
      else task?.reject(new Error(`ve o anh loi: ${reply.message}`));
      this.pump();
    });
    // Luồng chết (hết bộ nhớ, lỗi thư viện): báo lỗi cho việc đang làm; việc sau mở luồng mới.
    const drop = (error: Error): void => {
      const task = this.busy.get(worker);
      this.busy.delete(worker);
      const index = this.idle.indexOf(worker);
      if (index >= 0) this.idle.splice(index, 1);
      task?.reject(error);
      this.pump();
    };
    worker.on('error', (error) => drop(error instanceof Error ? error : new Error(String(error))));
    worker.on('exit', (code) => drop(new Error(`luong ve o anh thoat voi ma ${code}`)));
    return worker;
  }
}
