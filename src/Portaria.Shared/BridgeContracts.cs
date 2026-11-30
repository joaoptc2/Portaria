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

public enum BridgeCommandType
{
    /// <summary>Cadastrar a face nas catracas com validade.</summary>
    RegisterVisitor = 1,
    /// <summary>Cancelar o acesso (remover das catracas).</summary>
    RevokeVisitor = 2,
}

/// <summary>Comando enviado pelo Portal. Fica guardado no Portal até a Ponte confirmar (Ack).
/// Para RevokeVisitor, os campos de pessoa são só informativos.</summary>
public sealed record BridgeCommand(
    Guid CommandId,
    BridgeCommandType Type,
    Guid AccessRequestId,
    string VisitorName,
    string? Document,
    DateTime ValidFromUtc,
    DateTime ValidUntilUtc,
    bool HasPhoto,
    string? Notes);

/// <summary>Rotas HTTP da Ponte no Portal (autenticadas pelo cabeçalho <see cref="BridgeHubRoutes.KeyHeader"/>).</summary>
public static class BridgeHttpRoutes
{
    /// <summary>
    /// Foto do pedido. A Ponte baixa ao RECEBER o comando e guarda localmente — assim um
    /// pré-cadastro agendado para daqui a dias é cadastrado na hora certa mesmo sem internet.
    /// A foto não vai dentro da mensagem do SignalR para não esbarrar no limite de tamanho.
    /// </summary>
    public static string Photo(Guid accessRequestId) => $"/api/bridge/requests/{accessRequestId}/photo";
}

public enum BridgeReportKind
{
    /// <summary>Recebido e guardado na Ponte; aguardando o horário (pré-cadastro).</summary>
    Scheduled = 1,
    /// <summary>Enviado ao servidor facial; sincronizando com as catracas.</summary>
    Registering = 2,
    /// <summary>Face cadastrada em todas as catracas.</summary>
    Registered = 3,
    /// <summary>Falha permanente (ex.: foto sem rosto). Message traz o motivo.</summary>
    Failed = 4,
    /// <summary>Acesso removido das catracas.</summary>
    Revoked = 5,
    /// <summary>A pessoa passou na catraca. OccurredAtUtc = horário da passagem.</summary>
    Entered = 6,
}

/// <summary>Relatório da Ponte sobre um pedido. Reenviado até o Portal aceitar.</summary>
public sealed record BridgeReport(
    Guid ReportId,
    Guid AccessRequestId,
    BridgeReportKind Kind,
    string? Message,
    DateTime OccurredAtUtc,
    string? Where = null);
