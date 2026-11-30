namespace Portaria.Bridge;

public sealed class BridgeSettings
{
    public const string Section = "Bridge";

    /// <summary>Endereço do Portal na nuvem (ex.: https://portaria.seupredio.com.br).</summary>
    public string PortalUrl { get; set; } = string.Empty;

    /// <summary>Mesma chave configurada no Portal em Bridge:ApiKey.</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>Arquivo SQLite local (fila de comandos e relatórios).</summary>
    public string DataPath { get; set; } = "bridge.db";

    /// <summary>
    /// Quanto tempo antes do início do pré-cadastro a face é enviada às catracas. O 8190H só tem
    /// data de VENCIMENTO (não de início), então quem segura o "a partir de" é a Ponte.
    /// </summary>
    public int LeadTimeMinutes { get; set; } = 60;

    /// <summary>Intervalo de verificação da fila e do andamento dos cadastros.</summary>
    public int PollSeconds { get; set; } = 5;

    /// <summary>Intervalo de consulta de passagens na catraca (avisar "entrou").</summary>
    public int EntriesPollSeconds { get; set; } = 20;

    /// <summary>Sem confirmação das catracas depois disso, avisa o consultório (continua tentando).</summary>
    public int SlowSyncWarningMinutes { get; set; } = 3;

    /// <summary>Dias que os comandos concluídos ficam no banco local (auditoria) antes de apagar.</summary>
    public int KeepDoneDays { get; set; } = 30;
}

public sealed class AcessoFacialSettings
{
    public const string Section = "AcessoFacial";

    /// <summary>API do servidor facial na rede local (ex.: http://192.168.0.10:5000).</summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>Usuário de sistema no AcessoFacial (perfil Reception basta).</summary>
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;

    /// <summary>Ids dos controladores das catracas do térreo (Configurações → Controladores no AcessoFacial).</summary>
    public Guid[] TurnstileControllerIds { get; set; } = [];

    /// <summary>Aceitar certificado autoassinado do servidor local (só se ele usar HTTPS próprio).</summary>
    public bool AllowInvalidCertificate { get; set; }
}
