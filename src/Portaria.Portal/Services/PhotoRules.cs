namespace Portaria.Portal.Services;

/// <summary>
/// Confere a foto pelo CONTEÚDO (assinatura do arquivo), não pela extensão nem pelo Content-Type
/// que o navegador diz. A validação de rosto/tamanho final é do servidor facial (AcessoFacial):
/// ele converte para 480×640 e o aparelho recusa foto sem rosto — essa recusa volta como relatório.
/// </summary>
public static class PhotoRules
{
    public const int MinBytes = 2 * 1024;

    public static bool TryDetect(ReadOnlySpan<byte> data, out string contentType)
    {
        contentType = "";
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
            contentType = "image/jpeg";
        else if (data.Length >= 8 && data[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
            contentType = "image/png";
        else if (data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8))
            contentType = "image/webp";
        return contentType.Length > 0;
    }

    /// <summary>Lê e valida o arquivo enviado. Retorna a mensagem de erro (para a tela), ou null.</summary>
    public static async Task<(byte[]? Bytes, string? ContentType, string? Error)> ReadAsync(
        IFormFile? file, int maxBytes, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return (null, null, "Envie a foto do visitante.");
        if (file.Length > maxBytes)
            return (null, null, $"A foto passa de {maxBytes / (1024 * 1024)} MB. Tire outra ou reduza o tamanho.");

        await using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        var bytes = ms.ToArray();
        if (bytes.Length < MinBytes)
            return (null, null, "A foto parece incompleta. Tire a foto de novo.");
        if (!TryDetect(bytes, out var type))
            return (null, null, "Formato de foto não aceito. Use JPEG, PNG ou WebP.");
        return (bytes, type, null);
    }
}
