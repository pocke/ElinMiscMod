## Build

First, put `Directory.Build.props` with the following content in the root directory of the project.
Change the `ElinGamePath` and `WorkshopPath` to the path of your Elin installation.

```xml
<Project>
  <PropertyGroup>
    <ElinGamePath>C:\Program Files (x86)\Steam\steamapps\common\Elin</ElinGamePath>
  </PropertyGroup>
  <PropertyGroup>
    <WorkshopPath>C:\Program Files (x86)\Steam\steamapps\workshop\content</WorkshopPath>
  </PropertyGroup>
</Project>
```

After that, subscribe [YKFramework](https://steamcommunity.com/sharedfiles/filedetails/?id=3400020753) mod on Steam.

Then, run the following command to build the project.

```console
dotnet build
```

## Test

```console
dotnet test tests/ElinMiscMod.Tests
```

The tests link the source files they cover instead of referencing `ElinMiscMod.csproj`, because
building that project writes the DLL into the game folder. Add a new source file under test to the
`Compile` items of the test project.

## Files of the cloud save speedup

- `CloudSaveRecords/`, next to the DLL: what was in each cloud world when it was last saved or
  extracted.
- `MiscModsCloudLoad/`, in the data folder of the game: work files of a load. A load cut short can
  leave the previous folder of a world there, which the next start of the game puts back unless the
  world folder exists again.

When `cloud.zip` matches the last save, a backup of a cloud world holds only `cloud.zip` and
`index.txt`, and every file is copied otherwise. The game extracts such a backup without this mod.
Switching such a world to the local save and uninstalling the mod before switching it back
leaves the cloud backups taken with the mod without their data, because the original conversion
deletes `cloud.zip` before zipping.

## Layout of the exported CSVs

- `<version>/*.csv`: dumps of the `SourceManager` tables, one file per non-empty table.
- `<version>/extra/*.csv`: tables this mod builds itself, such as `zoneCharas.csv` and
  `zoneThings.csv`, which are read from the map files.

Call a new exporter that is not a table dump from `CsvExport.ExportExtras` and write to the
directory it passes. Everything in `extra/` has to be written before `CSV export finished` is
logged, because the export script of elin-chara-viewer stops the game at that line.

## Exporting CSVs from a depot-downloaded build

By default the source CSVs go into the `db/` of the
[elin-chara-viewer](https://github.com/pocke/elin-chara-viewer) checkout hardcoded in
`ExportConfig.cs`, and `versions/` there is updated to name the build. Set
`ELIN_DEPOT_EXPORT_DIR` to an absolute path to write the CSVs elsewhere and leave
`versions/` alone.

The game has to inherit the variable, so launch it from the same shell. Do not quote the
value: `set` keeps the quotes and `Path.Combine` rejects them on .NET Framework.

```console
set ELIN_DEPOT_EXPORT_DIR=C:\elin-export
"C:\elin-depot\Elin.exe"
```

Use a directory with no previous export in it. CSVs land in `<dir>\<version>\` and existing
files are not removed, so a run that died halfway can otherwise leave stale tables behind.

Which channel a depot build shipped on cannot be read from the build itself, so archiving the
export needs both `--db` and `--channel`. See "To add a version by hand" in the
[elin-chara-viewer README](https://github.com/pocke/elin-chara-viewer#readme) for the full
procedure.
