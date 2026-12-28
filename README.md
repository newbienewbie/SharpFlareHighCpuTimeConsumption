# SharpFlareSlowD1

a minimal demo that shows high cputime cost when using `SharpFlare` + `Async`.

Folder Structure:

- `sharpflare/`: Netwasm based Worker demo
    - `patch-netwasm-observer.mjs`: a dirty fix that walks around this issue.
- `tsflare/`: TypeScript based Worker demo, by contrast, comsumes realy low cpu time.

## Endpoints

| HTTP Method | PATH | note |
| --- | --- | --- |
| `GET` | `/ping` | replies `pong` |
| `GET` / `POST` | `/init` | creates table `bench_items` and inserts 100 items |
| `GET` | `/query?count=N` | execute `SELECT` |
| `GET` | `/delay?ms=N` | waits `N` ms without touching D1 |

Both `sharpflare/` and `tsflare/` expose the same endpoints.

```powershell
curl http://your-worker/ping
curl http://your-worker/init
curl http://your-worker/query?count=1
curl http://your-worker/query?count=10
curl http://your-worker/delay?ms=1000
```

Go to the Cloudflare Dashboard，find the Worker's `Observability` and inspect the metrics for requests. CPU time comsuption when using D1:

| item | ts | sharpflare|
|-------|-------|----------|
| init  | 5ms   |  150ms   |
| query(count=1) | 1ms   |  65ms    |
| query(count=10) | 12ms   |  560ms    |

CPU time comsuption when using plain `await Task.Delay(ms)`:

|  | item | ts | sharpflare|
|------|-------|-------|----------|
| 1 | delay(ms=1000) | 1ms   |  120sms  |
| 2 | delay(ms=1000) | <1ms   |  Worker exceeded CPU time limit    |
| 3 | delay(ms=1000) | <1ms   |  Worker exceeded CPU time limit    |


## The reason

`Netwasm` observes a promise with [`poll`](https://github.com/zion-sati/NetWasm/blob/5e4ac3bd2b5329ae55e29dc705d27317956045a2/src/NetWasm.Hosting/JavaScript/managed-async-export-observer.mjs#L6-L108) by default: 
```js
export function observeManagedAsyncExport({
  name,
  readStatus,
  readResult,
  complete,
  schedule = globalThis.setTimeout.bind(globalThis),
  cancelScheduled = globalThis.clearTimeout.bind(globalThis),
  registerAbort = () => () => {},
  takeExportFailure = () => null,
}) {
  // ...
  return new Promise((resolve, reject) => {

    // ...

    function poll() {
      if (settled) return;
      scheduled = false;
      try {
        const status = readStatus();
        if (status === 0) {
          timer = schedule(poll, 0);
          scheduled = true;
        } else if (status === 1) {
          finish(true, readResult());
        } else if (status === 2) {
          finish(false, new NetWasmManagedError(name), true);
        } else if (status === 3) {
          finish(false, new DOMException("managed operation was canceled", "AbortError"));
        } else {
          finish(false, new NetWasmHostError("managed async export status is invalid"));
        }
      } catch (cause) {
        finish(false, cause instanceof WebAssembly.RuntimeError
          ? cause
          : new NetWasmManagedError(name, { cause }));
      }
    }

    // ...

  });
}
```

Pay attention to this line:
```js
timer = schedule(poll, 0); // i.e. setTimeout(0, poll)
```
When hosted on the Cloudflare worker, it becomes something like busy-wait. As a result, almost every async invocation increases cputime cost and might finally **exceededs Worker CPU time limit**.

## Dirty Fix

`sharpflare/patch-netwasm-observer.mjs` patches the generated NetWasm 0.16.1 hosting files after `dotnet build`:

- keeps NetWasm's original timer-polling observer as the default;
- adds `observeManagedAsyncExportWithSubscription` and the `useEventDrivenAsyncExports` switch;
- enables `useEventDrivenAsyncExports: true` in the generated `shim.mjs` so this demo uses the event-driven progress path.

To compare against the legacy polling path, disable the switch before building:

```powershell
$env:EVENT_DRIVEN_ASYNC_EXPORTS = "false"
npx wrangler dev
```

## Proposed design changes

As the same way of the above drity fix, it might be good to use a subscription that lets the host `notifyExportProgress()` instead of asking the observer `schedule(poll,0)` itself.
