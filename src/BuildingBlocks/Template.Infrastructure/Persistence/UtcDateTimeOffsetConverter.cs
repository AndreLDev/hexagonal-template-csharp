using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Template.Infrastructure.Persistence;

/// <summary>
/// Grava qualquer <see cref="DateTimeOffset"/> como UTC truncado em MICROSSEGUNDOS.
/// Motivo: SQL Server guarda 100ns, Postgres guarda 1µs e SQLite não ordena DateTimeOffset.
/// Normalizando aqui, o mesmo dado tem o mesmo valor em qualquer banco — requisito para
/// migrar entre provedores sem perda e verificar por checksum.
/// </summary>
public sealed class UtcDateTimeOffsetConverter() : ValueConverter<DateTimeOffset, DateTime>(
    v => ToStorage(v),
    v => FromStorage(v))
{
    public static DateTime ToStorage(DateTimeOffset value)
    {
        var utc = value.UtcDateTime;
        return new DateTime(utc.Ticks - utc.Ticks % 10, DateTimeKind.Utc);
    }

    public static DateTimeOffset FromStorage(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
