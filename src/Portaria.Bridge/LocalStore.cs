using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using Portaria.Shared;

namespace Portaria.Bridge;

public enum CommandState
{
    /// <summary>Recebido; aguardando a hora (pré-cadastro) ou a vez na fila.</summary>
    Waiting = 0,
    /// <summary>Enviado ao AcessoFacial; aguardando as leitoras confirmarem.</summary>
    Registering = 1,
    /// <summary>Cadastrado nas leitoras; acompanhando entrada e saída.</summary>
    Registered = 2,
    /// <summary>Concluído (saiu, revogado, falhou de vez, venceu ou cancelado antes de executar).</summary>
    Done = 3,
}

public sealed class StoredCommand
{
    public required BridgeCommand Command { get; set; }
    public byte[]? Photo { get; set; }
    public string? PhotoContentType { get; set; }
    public CommandState State { get; set; }
    public Guid? RemoteVisitorId { get; set; }
    public int Attempts { get; set; }
    public DateTime? NextAttemptUtc { get; set; }
    public DateTime? RegisteringSinceUtc { get; set; }
    public bool SlowWarned { get; set; }
    public DateTime? EnteredAtUtc { get; set; }
    public DateTime? ExitedAtUtc { get; set; }
    /// <summary>Regra 2: o consultório já liberou a saída.</summary>
    public bool ExitAllowed { get; set; }
    /// <summary>Última passagem já tratada (para não contar a mesma duas vezes).</summary>
    public DateTime? LastEventUtc { get; set; }
    /// <summary>As leitoras no AcessoFacial precisam ser trocadas (depois de entrar / ao liberar a saída).</summary>
    public bool ControllersDirty { get; set; }
    public string? LastError { get; set; }
}

/// <summary>
/// Fila local em SQLite. É o que faz o prédio continuar funcionando sem internet: tudo que o
/// Portal mandou fica aqui (com a foto) e é executado na hora certa; tudo que a Ponte tem para
/// contar ao Portal fica na caixa de saída até ser entregue.
/// </summary>
public sealed class LocalStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _cs;
    private readonly Lock _lock = new();

    public LocalStore(IOptions<BridgeSettings> settings)
        : this(new SqliteConnectionStringBuilder { DataSource = settings.Value.DataPath }.ToString()) { }

    public LocalStore(string connectionString)
    {
        _cs = connectionString;
        using var c = Open();
        Exec(c, """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS commands (
                id TEXT PRIMARY KEY,
                request_id TEXT NOT NULL,
                type INTEGER NOT NULL,
                payload TEXT NOT NULL,
                photo BLOB NULL,
                photo_type TEXT NULL,
                state INTEGER NOT NULL,
                remote_id TEXT NULL,
                attempts INTEGER NOT NULL DEFAULT 0,
                next_attempt TEXT NULL,
                registering_since TEXT NULL,
                slow_warned INTEGER NOT NULL DEFAULT 0,
                entered_at TEXT NULL,
                last_error TEXT NULL,
                received_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_commands_state ON commands(state);
            CREATE INDEX IF NOT EXISTS ix_commands_request ON commands(request_id);
            CREATE TABLE IF NOT EXISTS reports (
                id TEXT PRIMARY KEY,
                payload TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            """);
        // Colunas acrescentadas depois da primeira versão (bancos já existentes ganham na partida).
        AddColumnIfMissing(c, "exited_at", "TEXT NULL");
        AddColumnIfMissing(c, "exit_allowed", "INTEGER NOT NULL DEFAULT 0");
        AddColumnIfMissing(c, "last_event", "TEXT NULL");
        AddColumnIfMissing(c, "controllers_dirty", "INTEGER NOT NULL DEFAULT 0");
    }

    private static void AddColumnIfMissing(SqliteConnection c, string column, string definition)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM pragma_table_info('commands') WHERE name = $n";
        cmd.Parameters.AddWithValue("$n", column);
        if (cmd.ExecuteScalar() is null) Exec(c, $"ALTER TABLE commands ADD COLUMN {column} {definition}");
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        return c;
    }

    private static void Exec(SqliteConnection c, string sql, params (string, object?)[] args)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private static string Iso(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc).ToString("O");
    private static string? Iso(DateTime? d) => d is { } v ? Iso(v) : null;
    private static DateTime? ParseIso(object v) => v is string s ? DateTime.Parse(s, null, System.Globalization.DateTimeStyles.RoundtripKind) : null;

    public bool Exists(Guid commandId)
    {
        lock (_lock)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM commands WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", commandId.ToString());
            return cmd.ExecuteScalar() is not null;
        }
    }

    /// <summary>Grava o comando recebido. Idempotente: o Portal pode reenviar.</summary>
    public void Insert(StoredCommand s)
    {
        lock (_lock)
        {
            using var c = Open();
            var now = Iso(DateTime.UtcNow);
            Exec(c, """
                INSERT OR IGNORE INTO commands (id, request_id, type, payload, photo, photo_type, state, exit_allowed, last_error, received_at, updated_at)
                VALUES ($id, $req, $type, $payload, $photo, $ptype, $state, $exit, $err, $now, $now)
                """,
                ("$id", s.Command.CommandId.ToString()), ("$req", s.Command.AccessRequestId.ToString()),
                ("$type", (int)s.Command.Type), ("$payload", JsonSerializer.Serialize(s.Command, Json)),
                ("$photo", s.Photo), ("$ptype", s.PhotoContentType), ("$state", (int)s.State),
                ("$exit", s.ExitAllowed ? 1 : 0), ("$err", s.LastError), ("$now", now));
        }
    }

    public void Update(StoredCommand s)
    {
        lock (_lock)
        {
            using var c = Open();
            Exec(c, """
                UPDATE commands SET payload = $payload, photo = $photo, photo_type = $ptype, state = $state, remote_id = $remote,
                    attempts = $attempts, next_attempt = $next, registering_since = $since, slow_warned = $slow,
                    entered_at = $entered, exited_at = $exited, exit_allowed = $exit, last_event = $lastev,
                    controllers_dirty = $dirty, last_error = $err, updated_at = $now
                WHERE id = $id
                """,
                ("$id", s.Command.CommandId.ToString()), ("$payload", JsonSerializer.Serialize(s.Command, Json)),
                ("$photo", s.Photo), ("$ptype", s.PhotoContentType),
                ("$state", (int)s.State), ("$remote", s.RemoteVisitorId?.ToString()), ("$attempts", s.Attempts),
                ("$next", Iso(s.NextAttemptUtc)), ("$since", Iso(s.RegisteringSinceUtc)),
                ("$slow", s.SlowWarned ? 1 : 0), ("$entered", Iso(s.EnteredAtUtc)), ("$exited", Iso(s.ExitedAtUtc)),
                ("$exit", s.ExitAllowed ? 1 : 0), ("$lastev", Iso(s.LastEventUtc)), ("$dirty", s.ControllersDirty ? 1 : 0),
                ("$err", s.LastError), ("$now", Iso(DateTime.UtcNow)));
        }
    }

    /// <summary>Comandos ainda em andamento (não concluídos), na ordem de chegada.</summary>
    public List<StoredCommand> Active() => Query("state <> $done ORDER BY received_at", ("$done", (int)CommandState.Done));

    public List<StoredCommand> ForRequest(Guid requestId) =>
        Query("request_id = $req ORDER BY received_at", ("$req", requestId.ToString()));

    private List<StoredCommand> Query(string where, params (string, object?)[] args)
    {
        lock (_lock)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"""
                SELECT payload, photo, photo_type, state, remote_id, attempts, next_attempt, registering_since,
                       slow_warned, entered_at, last_error, exited_at, exit_allowed, last_event, controllers_dirty
                FROM commands WHERE {where}
                """;
            foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
            using var r = cmd.ExecuteReader();
            var list = new List<StoredCommand>();
            while (r.Read())
            {
                list.Add(new StoredCommand
                {
                    Command = JsonSerializer.Deserialize<BridgeCommand>(r.GetString(0), Json)!,
                    Photo = r.IsDBNull(1) ? null : (byte[])r[1],
                    PhotoContentType = r.IsDBNull(2) ? null : r.GetString(2),
                    State = (CommandState)r.GetInt32(3),
                    RemoteVisitorId = r.IsDBNull(4) ? null : Guid.Parse(r.GetString(4)),
                    Attempts = r.GetInt32(5),
                    NextAttemptUtc = ParseIso(r[6]),
                    RegisteringSinceUtc = ParseIso(r[7]),
                    SlowWarned = r.GetInt32(8) != 0,
                    EnteredAtUtc = ParseIso(r[9]),
                    LastError = r.IsDBNull(10) ? null : r.GetString(10),
                    ExitedAtUtc = ParseIso(r[11]),
                    ExitAllowed = r.GetInt32(12) != 0,
                    LastEventUtc = ParseIso(r[13]),
                    ControllersDirty = r.GetInt32(14) != 0,
                });
            }
            return list;
        }
    }

    /// <summary>Apaga comandos concluídos antigos (a foto já foi apagada ao concluir).</summary>
    public void PruneDone(int keepDays)
    {
        lock (_lock)
        {
            using var c = Open();
            Exec(c, "DELETE FROM commands WHERE state = $done AND updated_at < $limit",
                ("$done", (int)CommandState.Done), ("$limit", Iso(DateTime.UtcNow.AddDays(-keepDays))));
        }
    }

    // ---------------------------------------------------------------- caixa de saída de relatórios

    public void EnqueueReport(BridgeReport report)
    {
        lock (_lock)
        {
            using var c = Open();
            Exec(c, "INSERT OR IGNORE INTO reports (id, payload, created_at) VALUES ($id, $p, $now)",
                ("$id", report.ReportId.ToString()), ("$p", JsonSerializer.Serialize(report, Json)), ("$now", Iso(DateTime.UtcNow)));
        }
    }

    public List<BridgeReport> PendingReports(int max = 100)
    {
        lock (_lock)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT payload FROM reports ORDER BY created_at LIMIT $max";
            cmd.Parameters.AddWithValue("$max", max);
            using var r = cmd.ExecuteReader();
            var list = new List<BridgeReport>();
            while (r.Read()) list.Add(JsonSerializer.Deserialize<BridgeReport>(r.GetString(0), Json)!);
            return list;
        }
    }

    public void RemoveReport(Guid reportId)
    {
        lock (_lock)
        {
            using var c = Open();
            Exec(c, "DELETE FROM reports WHERE id = $id", ("$id", reportId.ToString()));
        }
    }
}
