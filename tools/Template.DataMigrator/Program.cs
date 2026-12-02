using Template.Composition;
using Template.DataMigrator;
using Template.Infrastructure.Persistence;

// Uso:
//   dotnet run --project tools/Template.DataMigrator -- copy   <origem-provider> "<origem-cs>" <destino-provider> "<destino-cs>"
//   dotnet run --project tools/Template.DataMigrator -- verify <origem-provider> "<origem-cs>" <destino-provider> "<destino-cs>"
// Providers: Sqlite | Postgres | SqlServer

if (args.Length != 5 || args[0] is not ("copy" or "verify"))
{
    Console.Error.WriteLine("Uso: copy|verify <origem-provider> <origem-cs> <destino-provider> <destino-cs>");
    return 2;
}

var sourceProvider = Enum.Parse<DatabaseProvider>(args[1], ignoreCase: true);
var targetProvider = Enum.Parse<DatabaseProvider>(args[3], ignoreCase: true);

await using var source = ModuleCatalog.CreateContext(sourceProvider, args[2]);
await using var target = ModuleCatalog.CreateContext(targetProvider, args[4]);

var copier = new DatabaseCopier(Console.Out);
Console.WriteLine($"{args[0]}: {sourceProvider} → {targetProvider}");

var report = args[0] == "copy"
    ? await copier.CopyAsync(source, target)
    : await copier.VerifyAsync(source, target);

Console.WriteLine(report.Success ? "Verificação OK: dados idênticos." : "FALHA: divergência encontrada. NÃO faça o cutover.");
return report.Success ? 0 : 1;
