namespace Portaria.Portal;

public sealed class PortalOptions
{
    public const string Section = "Portal";

    /// <summary>Nome do prédio, mostrado no topo do app e nas notificações.</summary>
    public string BuildingName { get; set; } = "Portaria";


    /// <summary>Por quantas horas a face do visitante liberado pela portaria vale na catraca.</summary>
    public double WalkInValidityHours { get; set; } = 4;

    /// <summary>Pedido da portaria sem resposta do consultório expira depois disto.</summary>
    public int PendingTimeoutMinutes { get; set; } = 20;

    /// <summary>Até quantos dias à frente o consultório pode pré-cadastrar.</summary>
    public int PreRegistrationMaxDaysAhead { get; set; } = 60;

    /// <summary>Maior janela de validade de um pré-cadastro (ex.: tratamento de vários dias).</summary>
    public int PreRegistrationMaxSpanDays { get; set; } = 30;

    /// <summary>
    /// Retenção do cadastro de pessoas (LGPD): quem não volta ao prédio há este número de meses
    /// tem cadastro e foto apagados automaticamente. 0 = guardar até a administração apagar.
    /// </summary>
    public int PeopleRetentionMonths { get; set; }

    /// <summary>Buscas por CPF por usuário por minuto (portaria/consultório) — freia varredura de CPFs.</summary>
    public int CpfLookupsPerMinute { get; set; } = 20;

    /// <summary>Tamanho máximo da foto enviada (bytes).</summary>
    public int MaxPhotoBytes { get; set; } = 8 * 1024 * 1024;
}

public sealed class JwtOptions
{
    public const string Section = "Jwt";
    /// <summary>Chave HMAC — no mínimo 32 caracteres. Nunca versionar.</summary>
    public string Key { get; set; } = string.Empty;
    public string Issuer { get; set; } = "portaria";
    public int ExpiryHours { get; set; } = 12;
}

public sealed class BridgeOptions
{
    public const string Section = "Bridge";
    /// <summary>Chave compartilhada com a Ponte (cabeçalho X-Bridge-Key). Nunca versionar.</summary>
    public string ApiKey { get; set; } = string.Empty;
}

public sealed class SeedOptions
{
    public const string Section = "Seed";
    /// <summary>Administrador criado na primeira execução, se não houver nenhum usuário.</summary>
    public string? AdminUsername { get; set; }
    public string? AdminPassword { get; set; }
}

public sealed class PushOptions
{
    public const string Section = "Push";
    /// <summary>Contato exigido pelo padrão VAPID (mailto: ou https:).</summary>
    public string Subject { get; set; } = "mailto:admin@localhost";
}
