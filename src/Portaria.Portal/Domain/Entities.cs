using Portaria.Shared;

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
    /// <summary>Regra de uso da face para os visitantes deste consultório (ver <see cref="AccessRule"/>).</summary>
    public AccessRule Rule { get; set; } = AccessRule.SingleUse;
    public bool Active { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Cadastro permanente de quem já entrou no prédio, identificado pelo CPF. Quando a pessoa volta,
/// a portaria ou o consultório busca o CPF e reaproveita nome e foto — a foto é enviada de novo à
/// leitora a cada visita. Portaria e consultório só fazem busca exata por CPF; listar e consultar
/// o cadastro é exclusivo da administração.
/// </summary>
public class Person
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Só os 11 dígitos, sem pontuação. Único.</summary>
    public string Cpf { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Phone { get; set; }

    /// <summary>
    /// Quando a foto foi atualizada; nulo = sem foto. A foto em si fica em <see cref="PersonPhoto"/>
    /// (tabela à parte) para listas e buscas não carregarem centenas de KB por pessoa.
    /// </summary>
    public DateTime? PhotoUpdatedAtUtc { get; set; }
    public PersonPhoto? PhotoData { get; set; }
    /// <summary>Quando o titular consentiu (selfie) ou a portaria/consultório declarou o aviso.</summary>
    public DateTime? ConsentAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string? CreatedByName { get; set; }
    public DateTime? LastVisitAtUtc { get; set; }
}

/// <summary>Foto do rosto (dado biométrico — LGPD art. 11), guardada com o consentimento da pessoa.</summary>
public class PersonPhoto
{
    public Guid PersonId { get; set; }
    public byte[] Bytes { get; set; } = [];
    public string ContentType { get; set; } = "image/jpeg";
}

public enum TurnstileDirection
{
    Entry = 1,
    Exit = 2,
}

/// <summary>
/// Leitora facial do térreo. O Id é o MESMO do controlador no AcessoFacial (a Ponte cria lá e
/// devolve o Id). Aqui fica o que só o prédio sabe: se a leitora é de entrada ou de saída.
/// </summary>
public class Turnstile
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public TurnstileDirection Direction { get; set; }
    public bool Active { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Registro de cada passagem pela leitora (histórico de acessos da pessoa).</summary>
public class AccessEvent
{
    public long Id { get; set; }
    public Guid? PersonId { get; set; }
    public Guid AccessRequestId { get; set; }
    public Guid OfficeId { get; set; }
    public TurnstileDirection Direction { get; set; }
    public Guid? TurnstileId { get; set; }
    public string? TurnstileName { get; set; }
    public DateTime OccurredAtUtc { get; set; }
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
/// Pedido de acesso — tanto o pedido da portaria quanto o pré-cadastro do consultório. Sempre
/// ligado a uma <see cref="Person"/> (pelo CPF); nome e CPF ficam copiados aqui como estavam no
/// dia, para o histórico. A foto enviada à leitora é a da pessoa.
/// </summary>
public class AccessRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OfficeId { get; set; }
    public Office? Office { get; set; }
    public RequestOrigin Origin { get; set; }
    public RequestStatus Status { get; set; }

    /// <summary>Nulo só em pedidos antigos, de antes do cadastro de pessoas.</summary>
    public Guid? PersonId { get; set; }
    public Person? Person { get; set; }
    /// <summary>Regra do consultório no momento do pedido.</summary>
    public AccessRule Rule { get; set; } = AccessRule.SingleUse;

    public string VisitorName { get; set; } = string.Empty;
    public string? Document { get; set; }
    public string? Phone { get; set; }
    public string? Notes { get; set; }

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
    /// <summary>Regra 2: quando o consultório liberou a saída.</summary>
    public DateTime? ExitReleasedAtUtc { get; set; }
    public string? ExitReleasedByName { get; set; }
    public DateTime? ExitedAtUtc { get; set; }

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
    public BridgeCommandType Type { get; set; }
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
