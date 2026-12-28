using System.Diagnostics;
using System.Text;
using System.Text.Json.Serialization;
using SharpFlare;

namespace SharpFlareSlowD1;

public sealed class InitResult
{
    [JsonPropertyName("inserted")] public int Inserted { get; set; }
    [JsonPropertyName("elapsed_ms")] public double ElapsedMs { get; set; }
}

public sealed class QueryResult
{
    [JsonPropertyName("iterations")] public int Iterations { get; set; }
    [JsonPropertyName("rows")] public int Rows { get; set; }
    [JsonPropertyName("total_ms")] public double TotalMs { get; set; }
    [JsonPropertyName("first_ms")] public double FirstMs { get; set; }
    [JsonPropertyName("rest_avg_ms")] public double RestAvgMs { get; set; }
    [JsonPropertyName("d1_ms")] public double D1Ms { get; set; }
}

public sealed class DelayResult
{
    [JsonPropertyName("requested_ms")] public int RequestedMs { get; set; }
    [JsonPropertyName("elapsed_ms")] public double ElapsedMs { get; set; }
}

[JsonSerializable(typeof(InitResult))]
[JsonSerializable(typeof(QueryResult))]
[JsonSerializable(typeof(DelayResult))]
internal partial class AppJsonContext : JsonSerializerContext;

[Worker(JsonContext = typeof(AppJsonContext))]
public sealed class Worker : WorkerEntrypoint
{
    private const string DbBindingName = "DB";
    private const int SeedRows = 100;

    private const string QuerySql = """
        SELECT id, name, value
        FROM bench_items
        ORDER BY id
        LIMIT 100
        """;

    private static readonly CfRouter Router = new CfRouter()
        .Get("/ping", _ => CfResponse.OkText("pong"))
        .Get("/init", InitAsync)
        .Post("/init", InitAsync)
        .Get("/query", QueryAsync)
        .Get("/delay", DelayAsync);

    public override Task<CfResponse> FetchAsync(CfRequest request, CfEnv env, CfExecutionContext ctx)
        => Router.RunAsync(request, env, ctx);

    private static async Task<CfResponse> InitAsync(CfRouteContext ctx)
    {
        var sw = Stopwatch.StartNew();
        using var db = ctx.Env.GetD1(DbBindingName);

        using (var create = db.Prepare("""
            CREATE TABLE IF NOT EXISTS bench_items (
                id INTEGER PRIMARY KEY,
                name TEXT NOT NULL,
                value INTEGER NOT NULL
            )
            """))
        {
            await create.RunAsync();
        }

        var sql = new StringBuilder();
        sql.AppendLine("DELETE FROM bench_items;");
        for (var i = 1; i <= SeedRows; i++)
        {
            sql.Append("INSERT INTO bench_items (id, name, value) VALUES (")
                .Append(i)
                .Append(", 'item-")
                .Append(i)
                .Append("', ")
                .Append(i * 10)
                .AppendLine(");");
        }

        await db.ExecAsync(sql.ToString());
        sw.Stop();

        return CfResponse.Json(
            new InitResult
            {
                Inserted = SeedRows,
                ElapsedMs = sw.Elapsed.TotalMilliseconds,
            }
        );
    }

    private static async Task<CfResponse> DelayAsync(CfRouteContext ctx)
    {
        var ms = 100;
        if (int.TryParse(ctx.GetQuery("ms"), out var raw) && raw > 0)
        {
            ms = Math.Min(raw, 5000);
        }

        var sw = Stopwatch.StartNew();
        await Task.Delay(ms);
        sw.Stop();

        return CfResponse.Json(new DelayResult
        {
            RequestedMs = ms,
            ElapsedMs = sw.Elapsed.TotalMilliseconds,
        });
    }

    private static async Task<CfResponse> QueryAsync(CfRouteContext ctx)
    {
        var iterations = 1;
        if (int.TryParse(ctx.GetQuery("count"), out var raw) && raw > 0)
        {
            iterations = Math.Min(raw, 50);
        }

        using var db = ctx.Env.GetD1(DbBindingName);
        var timings = new List<double>(iterations);
        var rows = 0;
        var d1Ms = 0.0;
        var total = Stopwatch.StartNew();

        for (var i = 0; i < iterations; i++)
        {
            var sw = Stopwatch.StartNew();
            using var stmt = db.Prepare(QuerySql);
            var result = await stmt.AllAsync();
            sw.Stop();

            timings.Add(sw.Elapsed.TotalMilliseconds);
            rows = result.Results.Count;
            d1Ms += result.Meta?.Duration ?? 0;
        }

        total.Stop();

        return CfResponse.Json(
            new QueryResult
            {
                Iterations = iterations,
                Rows = rows,
                TotalMs = total.Elapsed.TotalMilliseconds,
                FirstMs = timings[0],
                RestAvgMs = timings.Count > 1 ? timings.Skip(1).Average() : 0,
                D1Ms = d1Ms / iterations,
            }
        );
    }
}
