interface D1Meta {
  duration?: number;
}

interface D1PreparedStatement {
  all<T = unknown>(): Promise<{ results: T[]; meta?: D1Meta }>;
  run(): Promise<unknown>;
}

interface D1Database {
  prepare(sql: string): D1PreparedStatement;
  exec(sql: string): Promise<unknown>;
}

interface Env {
  DB: D1Database;
}

interface Row {
  id: number;
  name: string;
  value: number;
}

const QuerySql = `
  SELECT id, name, value
  FROM bench_items
  ORDER BY id
  LIMIT 100
`;

export default {
  async fetch(request: Request, env: Env): Promise<Response> {
    const url = new URL(request.url);

    if (url.pathname === "/ping") {
      return new Response("pong");
    }

    if (
      url.pathname === "/init" &&
      (request.method === "GET" || request.method === "POST")
    ) {
      return init(env);
    }

    if (url.pathname === "/query" && request.method === "GET") {
      return query(env, url);
    }

    if (url.pathname === "/delay" && request.method === "GET") {
      return delay(url);
    }

    return new Response("Not Found", { status: 404 });
  },
};

async function init(env: Env): Promise<Response> {
  const started = performance.now();

  await env.DB.prepare(
  `
  CREATE TABLE IF NOT EXISTS bench_items (
    id INTEGER PRIMARY KEY,
    name TEXT NOT NULL,
    value INTEGER NOT NULL
  )
  `,
  ).run();

  let sql = "DELETE FROM bench_items;\n";
  for (let i = 1; i <= 100; i++) {
    sql += `INSERT INTO bench_items (id, name, value) VALUES (${i}, 'item-${i}', ${i * 10});\n`;
  }
  await env.DB.exec(sql);

  return json({
    inserted: 100,
    elapsed_ms: performance.now() - started,
  });
}

async function query(env: Env, url: URL): Promise<Response> {
  const raw = Number(url.searchParams.get("count") ?? "1");
  const iterations =
    Number.isFinite(raw) && raw > 0 ? Math.min(Math.floor(raw), 50) : 1;

  const timings: number[] = [];
  let rows = 0;
  let d1Ms = 0;
  const totalStart = performance.now();

  for (let i = 0; i < iterations; i++) {
    const sw = performance.now();
    const stmt = env.DB.prepare(QuerySql);
    const result = await stmt.all<Row>();
    timings.push(performance.now() - sw);
    rows = result.results.length;
    d1Ms += result.meta?.duration ?? 0;
  }

  const totalMs = performance.now() - totalStart;
  const restAvgMs =
    timings.length > 1
      ? timings.slice(1).reduce((sum, value) => sum + value, 0) /
        (timings.length - 1)
      : 0;

  return json({
    iterations,
    rows,
    total_ms: totalMs,
    first_ms: timings[0],
    rest_avg_ms: restAvgMs,
    d1_ms: d1Ms / iterations,
  });
}

async function delay(url: URL): Promise<Response> {
  const raw = Number(url.searchParams.get("ms") ?? "100");
  const ms =
    Number.isFinite(raw) && raw > 0 ? Math.min(Math.floor(raw), 5000) : 100;

  const sw = performance.now();
  await new Promise((resolve) => setTimeout(resolve, ms));
  const elapsed = performance.now() - sw;

  return json({
    requested_ms: ms,
    elapsed_ms: elapsed,
  });
}

function json(data: unknown): Response {
  return new Response(JSON.stringify(data), {
    headers: { "content-type": "application/json; charset=utf-8" },
  });
}
