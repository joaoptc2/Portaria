namespace Portaria.Portal.Services;

/// <summary>CPF: normalização (só dígitos) e conferência dos dígitos verificadores.</summary>
public static class Cpf
{
    /// <summary>Devolve os 11 dígitos se o CPF for válido; senão, null.</summary>
    public static string? Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var digits = new string(input.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length != 11) return null;
        if (digits.All(c => c == digits[0])) return null; // 000.000.000-00, 111..., etc.

        int Check(int length)
        {
            var sum = 0;
            for (var i = 0; i < length; i++) sum += (digits[i] - '0') * (length + 1 - i);
            var rest = sum % 11;
            return rest < 2 ? 0 : 11 - rest;
        }
        return Check(9) == digits[9] - '0' && Check(10) == digits[10] - '0' ? digits : null;
    }

    public static string Format(string digits) =>
        digits.Length == 11 ? $"{digits[..3]}.{digits[3..6]}.{digits[6..9]}-{digits[9..]}" : digits;

    /// <summary>Para listas e mensagens: ***.456.789-** (só a administração vê o número inteiro).</summary>
    public static string Mask(string digits) =>
        digits.Length == 11 ? $"***.{digits[3..6]}.{digits[6..9]}-**" : "***";
}
