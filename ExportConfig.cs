using System;
using System.IO;

namespace MiscMods;

internal static class ExportConfig
{
  private const string RepoPath = @"\\wsl.localhost\Ubuntu\home\pocke\ghq\github.com\pocke\elin-chara-viewer";

  private static readonly string DepotExportDir = Environment.GetEnvironmentVariable("ELIN_DEPOT_EXPORT_DIR")?.Trim();

  internal static bool IsDepotExport => !string.IsNullOrWhiteSpace(DepotExportDir);

  internal static string CsvDir => IsDepotExport ? DepotExportDir : Path.Combine(RepoPath, "db");

  internal static string VersionsDir => Path.Combine(RepoPath, "versions");
}
