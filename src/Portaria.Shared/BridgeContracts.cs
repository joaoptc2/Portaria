namespace Portaria.Shared;

/// <summary>
/// Contrato entre o Portal (nuvem) e a Ponte (servidor local do prédio).
///
/// A Ponte abre a conexão para o Portal (SignalR em <see cref="BridgeHubRoutes.Path"/>), nunca o
/// contrário: a rede dos controladores faciais não fica exposta e os consultórios nunca a
/// alcançam. Toda mensagem tem um Id para ser idempotente — a conexão cai e volta, e o mesmo
/// comando ou relatório pode chegar duas vezes.
/// </summary>
public static class BridgeHubRoutes
{
    public const string Path = "/hubs/bridge";
    public const string KeyHeader = "X-Bridge-Key";

    // Portal → Ponte
    public const string ReceiveCommand = "ReceiveCommand";

    // Ponte → Portal
    public const string AckCommand = "AckCommand";
    public const string Report = "Report";
}

/// <summary>Rotas HTTP da Ponte no Portal (autenticadas pelo cabeçalho <see cref="BridgeHubRoutes.KeyHeader"/>).</summary>
public static class BridgeHttpRoutes
{
    /// <summary>
    /// Foto da pessoa do pedido. A Ponte baixa ao RECEBER o comando e guarda localmente — assim
    /// um pré-cadastro agendado para daqui a dias é cadastrado na hora certa mesmo sem internet.
    /// A foto não vai dentro da mensagem do SignalR para não esbarrar no limite de tamanho.
    /// </summary>
    public static string Photo(Guid accessRequestId) => $"/api/bridge/requests/{accessRequestId}/photo";
}

/// <summary>Regra de uso da face, definida por consultório.</summary>
public enum AccessRule
{
    /// <summary>
    /// Regra 1: a face vale para UMA entrada e UMA saída. Ao entrar, sai das leitoras de entrada
    /// (não entra de novo); ao sair, é removida de todas.
    /// </summary>
    SingleUse = 1,

    /// <summary>
    /// Regra 2: a face vale para a entrada; a saída só abre depois que o consultório libera
    /// (evita o paciente sair antes da hora). Ao sair, é removida de todas.
    /// </summary>
    ExitRelease = 2,
}

public enum BridgeCommandType
{
    /// <summary>Cadastrar a face nas leitoras com validade, conforme a regra.</summary>
    RegisterVisitor = 1,
    /// <summary>Cancelar o acesso (remover de todas as leitoras).</summary>
    RevokeVisitor = 2,
    /// <summary>Regra 2: o consultório liberou a saída — pôr a face nas leitoras de saída.</summary>
    AllowExit = 3,
}

/// <summary>
/// Comando enviado pelo Portal. Fica guardado no Portal até a Ponte confirmar (Ack).
/// Para RevokeVisitor e AllowExit, os campos de pessoa são só informativos. As listas de
/// leitoras vêm do cadastro de catracas do Portal no momento do envio.
/// </summary>
public sealed record BridgeCommand(
    Guid CommandId,
    BridgeCommandType Type,
    Guid AccessRequestId,
    string VisitorName,
    string? Document,
    DateTime ValidFromUtc,
    DateTime ValidUntilUtc,
    bool HasPhoto,
    string? Notes,
    AccessRule Rule = AccessRule.SingleUse,
    Guid[]? EntryControllerIds = null,
    Guid[]? ExitControllerIds = null,
    bool ExitAllowed = false);

public enum BridgeReportKind
{
    /// <summary>Recebido e guardado na Ponte; aguardando o horário (pré-cadastro).</summary>
    Scheduled = 1,
    /// <summary>Enviado ao servidor facial; sincronizando com as leitoras.</summary>
    Registering = 2,
    /// <summary>Face cadastrada em todas as leitoras.</summary>
    Registered = 3,
    /// <summary>Falha permanente (ex.: foto sem rosto). Message traz o motivo.</summary>
    Failed = 4,
    /// <summary>Acesso removido das leitoras.</summary>
    Revoked = 5,
    /// <summary>A pessoa passou na leitora de ENTRADA. OccurredAtUtc = horário da passagem.</summary>
    Entered = 6,
    /// <summary>A pessoa passou na leitora de SAÍDA. A face já foi removida.</summary>
    Exited = 7,
}

/// <summary>Relatório da Ponte sobre um pedido. Reenviado até o Portal aceitar.</summary>
public sealed record BridgeReport(
    Guid ReportId,
    Guid AccessRequestId,
    BridgeReportKind Kind,
    string? Message,
    DateTime OccurredAtUtc,
    string? Where = null,
    Guid? ControllerId = null);

// ------------------------------------------------------------------ gestão das catracas (RPC)

/// <summary>
/// Chamadas que o Portal faz à Ponte e esperam resposta na hora (tela de Catracas do admin).
/// A Ponte repassa ao AcessoFacial (rotas api/controllers) com o usuário de sistema dela.
/// </summary>
public static class BridgeRpc
{
    public const string ListTurnstiles = "ListTurnstiles";
    public const string SaveTurnstile = "SaveTurnstile";
    public const string DeleteTurnstile = "DeleteTurnstile";
    public const string TestTurnstile = "TestTurnstile";
}

/// <summary>Leitora como o AcessoFacial a conhece, com o estado de conexão.</summary>
public sealed record RemoteTurnstile(
    Guid Id, string Name, string IpAddress, int Port, string SerialNumber,
    bool Online, DateTime? LastSeenUtc, string? LastError);

/// <summary>Criar (Id nulo) ou editar uma leitora no AcessoFacial. Senha vazia = manter/usar a padrão.</summary>
public sealed record SaveTurnstileRequest(
    Guid? Id, string Name, string IpAddress, int Port, string SerialNumber, string? Password);

public sealed record RpcResult<T>(bool Ok, string? Error, T? Value)
{
    public static RpcResult<T> Success(T value) => new(true, null, value);
    public static RpcResult<T> Fail(string error) => new(false, error, default);
}
