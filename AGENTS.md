# AGENTS.md — Balansoft Access VBA Agent (NIM Direct)

COM Add-in para **Microsoft Access 2010+ (32-bit)** que integra NVIDIA NIM en el VBE.
Stack: C# 10, .NET Framework 4.8, WinForms, enlace tardío (`dynamic`) sin PIAs de Office.
ProgID: `Balansoft.AIAddin.Access` | CLSID: `{d31bf73e-dbe1-4739-84bc-2c974fcd3171}`.
Estado de cada feature: `specs/README.md` (specs 001–014). El add-in aún no carga en Access (pendiente punto de entrada COM, spec 001).

## Requisitos

- .NET SDK 9.0.x
- Windows PowerShell 5.1 (scripts de registro en **PowerShell x86**)
- Access 32-bit solo para verificación manual

## Comandos canónicos

```powershell
# Build Debug x86 (siempre los .csproj, nunca el .slnx)
dotnet build src\Balansoft.AIAddin.Access\Balansoft.AIAddin.Access.csproj -c Debug -p:Platform=x86 -p:PlatformTarget=x86 -v:minimal --nologo

# Build de tests (arrastra la referencia al proyecto principal)
dotnet build tests\Balansoft.AIAddin.Tests\Balansoft.AIAddin.Tests.csproj -c Debug -p:Platform=x86 -p:PlatformTarget=x86

# Tests unitarios (99, sin integración NIM; .runsettings filtra Category=Integration)
dotnet vstest tests\Balansoft.AIAddin.Tests\bin\x86\Debug\net48\Balansoft.AIAddin.Tests.dll /Settings:.runsettings /Platform:x86

# Un área concreta
dotnet vstest <dll> /Settings:.runsettings /Platform:x86 /TestCaseFilter:"FullyQualifiedName~<Área>"

# Atajos recomendados
.\scripts\dev.ps1 build
.\scripts\dev.ps1 release
.\scripts\dev.ps1 test -Filter "FullyQualifiedName~Bridge"
.\scripts\dev.ps1 pack          # Pack.ps1 -Configuration Release
.\scripts\dev.ps1 reg           # RegisterAddin.ps1 (PowerShell x86)
.\scripts\dev.ps1 unreg
```

## Reglas de build (no negociables)

- **No compiles `Balansoft.AIAddin.slnx` directamente**: `Platform` no se propaga a proyectos SDK-style y la salida va a `bin\<Config>\` en vez de `bin\<Arch>\<Config>\net48\`. Compila siempre los `.csproj`.
- **Siempre pasa `-p:Platform=x86 -p:PlatformTarget=x86`**. Access de 32 bits no carga ensamblados x64. Los archivos de proyecto no fijan la arquitectura (Constitution P3).
- `TreatWarningsAsErrors=true`, `WarningLevel=4` → 0 warnings bloquean el merge.
- `LangVersion=10`, `Nullable=annotations`, net48: sin `Task.WaitAsync`, sin raw strings, sin `System.Net.Http.Json`, sin E/S de archivos async.

## Reglas duras (CI las verifica y bloquea el merge)

1. Sin `Microsoft.Office.Interop.*` en `src/`.
2. Sin `Marshal.GetActiveObject` ni ROT.
3. `dynamic` solo en `Helpers/BlsComHelper.cs`.
4. Sin `Thread.Sleep` en `tests/`.
5. API key solo en DPAPI (`BlsSecureStore`, `CurrentUser`): nunca en logs, excepciones, JSON, registry ni disco.
6. Errores COM/NIM propagan con categoría + mensaje original; prohibido `catch (Exception) { }` ni éxito falso.
7. Todo acceso a VBE/Access desde hilos no-UI pasa por `IUiScheduler` (marshaling explícito).
8. Pipe: framing `[uint32 LE longitud][UTF-8 JSON]`, máx 1 MB. Las clases `NamedPipe*` anteponen `\\.\pipe\` — usar el nombre pelado (`BlsPipeFraming.DefaultPipeName`).
9. Identidad de proyecto: SHA-256 de la ruta normalizada.
10. Un `CancellationTokenSource` por turno de usuario.

## Tests

- 99 tests MSTest, x86, net48. En net48 **`dotnet test` no sirve** (sustituye el host de tests): usar `dotnet vstest`.
- Integración NIM (`Category=Integration`) necesita `NIM_API_KEY` (copia `.env.example` a `.env`, nunca se commitea) y no corre en CI.
- net48: para espera con timeout usar `tests/.../TaskTestExtensions.cs`.

## Versionado y releases

- Nerdbank.GitVersioning (`version.json`, base 0.1, SemVer 2). Versión de tags `vX.Y.Z` + altura de commit.
- Local: `.\scripts\Pack.ps1 -Configuration Release` → `Balansoft.AIAddin.Access-<version>-x86.zip` + `version.txt`.
- Push de tag `v*` en `main` → `release.yml` → GitHub Release con ZIP.
- `CHANGELOG.md` (Keep a Changelog) se actualiza a mano en cada PR.

## Documentación y nombres (CI verifica enlaces)

- Specs: `specs/NNN-<SLUG>.md` (mayúsculas). ADRs: `docs/design/ADR-NNN-<SLUG>.md` (ADR-001..014).
- Si un ADR y el código discrepan, gana el ADR: actualízalo en el mismo PR.
- Skills: `.opencode/skills/bls-*/SKILL.md`.
- Enlaces entre Markdown (AGENTS.md, MEMORY.md, docs, specs, skills) son verificados: no dejes referencias rotas.

## PR y commits

- Convencionales: `feat:`, `fix:`, `docs:`, `test:`, `chore:` con `(refs design/...)` o `(closes #n)`.
- Un commit por feature; squash merge a `main`.
- PR usa `.github/PULL_REQUEST_TEMPLATE.md` (checklist de rechazo: sin PIAs, sin ROT, `dynamic` aislado, marshaling UI, API key en DPAPI, errores propagados, x86, 0 warnings, sin `Thread.Sleep` en tests, tests ADR del cambio incluidos).

## Gotchas operativos

- `RegisterAddin.ps1` / `UnregisterAddin.ps1` exigen PowerShell x86 (`SysWOW64`); `dev.ps1 reg` ya lo maneja.
- `Scaffold.ps1` está roto (errores de parser, líneas 762-775): no usarlo.
- `dist/` y `*.zip` están en `.gitignore` (salidas de build).
- `BalansoftTest.accdb` en la raíz es para verificar en Access real; la suite de tests no lo usa.
- Modelo NIM por defecto: `nvidia/nemotron-3-ultra-550b-a55b` (override con `NIM_MODEL`).
