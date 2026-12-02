namespace Template.SharedKernel;

/// <summary>
/// Dinheiro em unidades mínimas inteiras (centavos): portável para qualquer banco
/// (BIGINT) e sem erro de arredondamento.
/// </summary>
public sealed record Money
{
    private Money(long cents, string currency)
    {
        Cents = cents;
        Currency = currency;
    }

    public long Cents { get; private init; }
    public string Currency { get; private init; }

    public static Result<Money> Create(long cents, string currency)
    {
        if (cents < 0)
            return Error.Validation("money.negative", "Valor monetário não pode ser negativo.");
        if (string.IsNullOrWhiteSpace(currency) || currency.Length != 3 || !currency.All(char.IsAsciiLetter))
            return Error.Validation("money.currency", "Moeda deve ser um código ISO 4217 de 3 letras.");
        return new Money(cents, currency.ToUpperInvariant());
    }

    public Result<Money> Add(Money other) =>
        other.Currency != Currency
            ? Error.Validation("money.currency_mismatch", "Não é possível somar moedas diferentes.")
            : new Money(checked(Cents + other.Cents), Currency);

    public override string ToString() => $"{Currency} {Cents / 100m:0.00}";
}
