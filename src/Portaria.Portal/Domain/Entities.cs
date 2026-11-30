namespace Portaria.Portal.Domain;

public enum UserRole
{
    Admin = 1,
    Portaria = 2,
    Consultorio = 3,
}

/// <summary>Consultório (ou sala comercial). Cada um é independente: só vê o próprio chat e pedidos.</summary>
public class Office
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    /// <summary>Andar, como a portaria fala ("5º andar", "Térreo").</summary>
    public string? Floor { get; set; }
    /// <summary>Número da sala.</summary>
    public string? Room { get; set; }
    public bool Active { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class AppUser
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Username { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public UserRole Role { get; set; }
    /// <summary>Obrigatório para <see cref="UserRole.Consultorio"/>.</summary>
    public Guid? OfficeId { get; set; }
    public Office? Office { get; set; }
    public bool Active { get; set; } = true;
    /// <summary>Muda a cada troca de senha/desativação: invalida tokens antigos.</summary>
    public Guid SecurityStamp { get; set; } = Guid.NewGuid();
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

public enum MessageKind
{
    Text = 1,
    /// <summary>Cartão de pedido de liberação (portaria → consultório).</summary>
    AccessRequest = 2,
    /// <summary>Aviso do sistema (decisão, entrada na catraca, falha de cadastro...).</summary>
    System = 3,
}

/// <summary>Mensagem do chat. Há uma conversa por consultório: portaria ↔ consultório.</summary>
public class Message
{
    public long Id { get; set; }
    public Guid OfficeId { get; set; }
    public Guid? SenderUserId { get; set; }
    public AppUser? Sender { get; set; }
    public MessageKind Kind { get; set; }
    public string Body { get; set; } = string.Empty;
    public Guid? AccessRequestId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Até onde cada usuário leu cada conversa (contador de não lidas).</summary>
public class ReadMarker
{
    public Guid UserId { get; set; }
    public Guid OfficeId { get; set; }
    public long LastReadMessageId { get; set; }
}

public enum RequestOrigin
{
    /// <summary>A pessoa chegou na portaria e a portaria pediu liberação.</summary>
    Portaria = 1,
    /// <summary>O consultório cadastrou antes: a pessoa não para na portaria.</summary>
    PreRegistration = 2,
}

public enum RequestStatus
{
    /// <summary>Aguardando o consultório decidir (só origem Portaria).</summary>
    Pending = 1,
    Approved = 2,
    Denied = 3,
    Cancelled = 4,
    /// <summary>Ninguém respondeu a tempo / pré-cadastro venceu sem foto.</summary>
    Expired = 5,
    /// <summary>Pré-cadastro aguardando a selfie do visitante.</summary>
    AwaitingPhoto = 6,
}

/// <summary>Situação do cadastro da face nas catracas (relatada pela Ponte).</summary>
public enum AccessStatus
{
    NotSent = 0,
    /// <summary>Comando gravado no Portal, aguardando a Ponte buscar.</summary>
    Queued = 1,
    /// <summary>A Ponte recebeu; aguardando o horário do pré-cadastro.</summary>
    Scheduled = 2,
    Registering = 3,
    Registered = 4,
    Failed = 5,
    Revoked = 6,
}

/// <summary>
/// Pedido de acesso — tanto o pedido da portaria quanto o pré-cadastro do consultório.
/// A foto é dado biométrico (LGPD, art. 11): fica aqui só até a Ponte confirmar o cadastro
/// (ou o pedido ser recusado/cancelado) e então é apagada — ver PhotoPurgeService.
/// </summary>
public class AccessRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OfficeId { get; set; }
    public Office? Office { get; set; }
    public RequestOrigin Origin { get; set; }
    public RequestStatus Status { get; set; }

    public string VisitorName { get; set; } = string.Empty;
    public string? Document { get; set; }
    public string? Phone { get; set; }
    public string? Notes { get; set; }

    public byte[]? Photo { get; set; }
    public string? PhotoContentType { get; set; }
    public DateTime? PhotoPurgedAtUtc { get; set; }
    /// <summary>Consentimento do titular (selfie pelo link) ou declarado pela portaria/consultório.</summary>
    public DateTime? ConsentAtUtc { get; set; }

    /// <summary>Token do link de selfie (pré-cadastro sem foto). Nulo depois de usado.</summary>
    public string? SelfieToken { get; set; }

    public DateTime ValidFromUtc { get; set; }
    public DateTime ValidUntilUtc { get; set; }

    public Guid? CreatedByUserId { get; set; }
    public string? CreatedByName { get; set; }
    public Guid? DecidedByUserId { get; set; }
    public string? DecidedByName { get; set; }
    public DateTime? DecidedAtUtc { get; set; }
    public string? DecisionNote { get; set; }

    public AccessStatus AccessStatus { get; set; }
    public string? AccessMessage { get; set; }
    public DateTime? EnteredAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Controle de concorrência otimista (duas pessoas clicando ao mesmo tempo).</summary>
    public Guid Version { get; set; } = Guid.NewGuid();
}

/// <summary>Caixa de saída para a Ponte: o comando fica aqui até a Ponte confirmar o recebimento.</summary>
public class OutboxCommand
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccessRequestId { get; set; }
    public Portaria.Shared.BridgeCommandType Type { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastSentAtUtc { get; set; }
    public DateTime? AckedAtUtc { get; set; }
}

/// <summary>Relatórios já processados — a Ponte reenvia até ter certeza, então deduplicamos.</summary>
public class ProcessedReport
{
    public Guid Id { get; set; }
    public DateTime ProcessedAtUtc { get; set; } = DateTime.UtcNow;
}

public class PushSubscription
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string Endpoint { get; set; } = string.Empty;
    public string P256dh { get; set; } = string.Empty;
    public string Auth { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Chave/valor para o que o sistema gera sozinho (ex.: chaves VAPID do push).</summary>
public class SystemSetting
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}
