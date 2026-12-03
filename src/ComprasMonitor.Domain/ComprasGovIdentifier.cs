namespace ComprasMonitor.Domain;

/// <summary>
/// comprasgov_id = UASG(6) + modalidade(2) + numero(5, zeros à esquerda) + ano(4) = 17 dígitos.
/// Regra confirmada em COMPRASGOV_API_MAPEADA.md com duas amostras reais.
/// </summary>
public static class ComprasGovIdentifier
{
    public static string Build(int uasg, int modalidadeCodigo, int numero, int ano)
    {
        if (uasg is < 0 or > 999_999)
            throw new ArgumentOutOfRangeException(nameof(uasg), "UASG deve ter até 6 dígitos.");
        if (modalidadeCodigo is < 0 or > 99)
            throw new ArgumentOutOfRangeException(nameof(modalidadeCodigo), "Modalidade deve ter até 2 dígitos.");
        if (numero is < 0 or > 99_999)
            throw new ArgumentOutOfRangeException(nameof(numero), "Número deve ter até 5 dígitos.");
        if (ano is < 0 or > 9999)
            throw new ArgumentOutOfRangeException(nameof(ano), "Ano deve ter até 4 dígitos.");

        return $"{uasg:D6}{modalidadeCodigo:D2}{numero:D5}{ano:D4}";
    }
}
