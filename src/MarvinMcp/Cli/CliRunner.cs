using System.Globalization;
using MarvinMcp.Auth;

namespace MarvinMcp.Cli;

public static class CliRunner
{
    public static int Run(string[] args, TextWriter? output = null, TextWriter? error = null)
    {
        var stdout = output ?? Console.Out;
        var stderr = error ?? Console.Error;

        if (args is ["connections", "list"])
        {
            return ListConnections(stdout, stderr);
        }
        if (args is ["connections", "revoke", var id] && !string.IsNullOrWhiteSpace(id))
        {
            return RevokeConnection(id, stdout, stderr);
        }

        stderr.WriteLine("Usage: MarvinMcp connections list | connections revoke <id>");
        return 2;
    }

    private static int ListConnections(TextWriter stdout, TextWriter stderr)
    {
        var store = OpenStore(stderr, out var code);
        if (store is null)
        {
            return code;
        }
        var rows = store.ListConnections();
        if (rows.Count == 0)
        {
            stdout.WriteLine("No connections.");
            return 0;
        }

        var headers = new[] { "ID", "LABEL", "CLIENT", "FULL TOKEN", "CREATED", "STATUS" };
        var data = rows.Select(row => new[]
        {
            row.Id,
            row.Label ?? "",
            row.ClientName,
            row.HasFullToken ? "yes" : "no",
            DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedAt).UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC",
            row.Revoked ? "revoked" : "active",
        }).ToList();

        var widths = new int[headers.Length];
        for (var i = 0; i < headers.Length; i++)
        {
            widths[i] = Math.Max(headers[i].Length, data.Max(row => row[i].Length));
        }

        stdout.WriteLine(Format(headers, widths));
        foreach (var row in data)
        {
            stdout.WriteLine(Format(row, widths));
        }
        return 0;
    }

    private static int RevokeConnection(string id, TextWriter stdout, TextWriter stderr)
    {
        var store = OpenStore(stderr, out var code);
        if (store is null)
        {
            return code;
        }
        if (!store.RevokeConnection(id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))
        {
            stderr.WriteLine($"Connection not found or already revoked: {id}");
            return 1;
        }
        stdout.WriteLine($"Revoked connection {id}.");
        return 0;
    }

    private static AuthStore? OpenStore(TextWriter stderr, out int code)
    {
        code = 0;
        var dataDir = Environment.GetEnvironmentVariable("MCP_DATA_DIR");
        if (string.IsNullOrWhiteSpace(dataDir))
        {
            dataDir = "/data";
        }
        var path = Path.Combine(dataDir, "marvin.db");
        if (!File.Exists(path))
        {
            stderr.WriteLine($"Database not found: {path}");
            code = 1;
            return null;
        }
        var store = new AuthStore(path);
        store.Initialize();
        return store;
    }

    private static string Format(string[] cells, int[] widths) =>
        string.Join("  ", cells.Select((cell, index) => cell.PadRight(widths[index]))).TrimEnd();
}
