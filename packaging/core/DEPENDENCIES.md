# Dependencies

- .NET 10 (`net10.0`) runtime for frameworks-dependent use. The desktop clients,
  CLI and Server are published self-contained; a library consumer needs the
  .NET 10 runtime installed (or publish self-contained).
- `AssetsTools.NET` **3.0.6** (NuGet) — used by the in-process catalog extraction
  services in `FesticalDoomsday.Client.Services.CatalogExtraction` and
  `OpcodesUpdateService`. It is declared as a package dependency in the NuGet
  package; when referencing the raw DLL, add it with:

```bash
dotnet add package AssetsTools.NET --version 3.0.6
```

No Avalonia, WPF, SkiaSharp or UI framework package is required.
