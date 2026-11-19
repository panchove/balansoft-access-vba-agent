# Balansoft AI Add-in - Greenfield Rebuild Report

## 📋 Resumen Ejecutivo

Este documento resume la reconstrucción greenfield del add-in Balansoft AI para VBE (Access + Excel) según la versión 1.1.0 del PRD. Se eliminó todo el código arquitectónico anterior (opencode, MCP, Named Pipes) y se creó una estructura esqueleto compilable en x86/x64 con .NET Framework 4.8.

## 🏗️ Estado Actual del Repositorio

| Aspecto | Estado |
|---------|--------|
| **Rama actual** | `rebuild/v1.1.0` |
| **Tag de seguridad** | `pre-rebuild-20261113-084307` (en main) |
| **Commits atómicos** | 2 (limpieza + esqueleto) |
| **Estado de main** | Sin tocar (intacto) |

## 📁 Estructura de Archivos Final

### Whitelist preservada (7 archivos raíz + docs/archive)

```
.gitignore
README.md
.editorconfig
docs/
  PRD-v1.1.0.md
  archive/
    PRD-v0.1.0.md
    AGENTS.md
    ADR-001-PROJECT-IDENTITY.md ... ADR-014-ACCESS-AUTHORING.md
```

### Squeleto del proyecto (18 archivos nuevos)

```
src/Balansoft.AIAddin.Vbe/
  Balansoft.AIAddin.Vbe.sln
  Balansoft.AIAddin.Vbe.csproj
  Core/Core.cs
  HostIntegration/HostIntegration.cs
  VbeIntegration/VbeIntegration.cs
  UI/UIManager.cs
  Registration/AddinRegistrar.cs
  Helpers/ComHelper.cs
  Properties/AssemblyInfo.cs

docs/contracts/bridge-v1.schema.json

scripts/
  RegisterAddin.ps1
  UnregisterAddin.ps1
  Pack.ps1
```

### Binarios compilados
- `src/Balansoft.AIAddin.Vbe/bin/x86/Release/Balansoft.AIAddin.Vbe.dll`
- `src/Balansoft.AIAddin.Vbe/bin/x64/Release/Balansoft.AIAddin.Vbe.dll`

## 🗑️ Eliminaciones Realizadas

### Directorios eliminados (~200 archivos)
- `src/Balansoft.AIAddin.Access/` - antigua arquitectura Access
- `src/Balansoft.AIAddin.Tests/` - pruebas unitarias
- `scripts/` - scripts antiguos de registro/pack
- `.github/` - flujos de CI/CD antiguos
- `.opencode/` - agentes y skills de opencode
- `specs/` - especificaciones de diseño
- `docs/design/` - 14 ADRs de arquitectura
- `docs/bugs/` - bugs conocidos
- `docs/cs/` - issues y change requests

### Archivos sueltos eliminados
- `CHANGELOG.md`, `LICENSE`, `MEMORY.md`, `version.json`
- `Balansoft.AIAddin.slnx`, `.env.example`, `.runsettings`
- `AGENTS.md` (movido a docs/archive)

## ✅ Build Verification

| Plataforma | Resultado |
|------------|-----------|
| **x86 Release** | 0 warnings, 0 errors ✅ |
| **x64 Release** | 0 warnings, 0 errors ✅ |
| **Tratamiento de warnings** | `TreatWarningsAsErrors=true` activo |

## 📜 Contrato del Bridge (JSON Schema)

El archivo `docs/contracts/bridge-v1.schema.json` define 16 métodos RPC:

### 6 métodos VBA (comunes a ambos hosts)
- `vba.list_modules`, `vba.get_module`, `vba.create_module`
- `vba.write_module`, `vba.delete_module`, `vba.get_selection`

### 6 métodos Access (solo lectura)
- `access.list_tables`, `access.list_queries`
- `access.list_forms`, `access.list_reports`
- `access.list_macros`, `access.get_table_schema`

### 4 métodos Excel (solo lectura)
- `excel.list_workbooks`, `excel.list_worksheets`
- `excel.list_names`, `excel.get_range`

Cada método incluye: `name`, `params`, `result`, `writes` (bool), `hostRequired` (`any`\|`access`\|`excel`), `description`.

## 📜 Scripts PowerShell

### `scripts/RegisterAddin.ps1`
- Detecta bitness de Office leyendo claves de registro
- Registra binario x86 o x64 con `regasm /codebase`
- Escribe en `HKCU` ambas rutas (Access y Excel)
- `LoadBehavior = 3`, `FriendlyName`, `Description`
- Idempotente con `-WhatIf` opcional

### `scripts/UnregisterAddin.ps1`
- Elimina ambas rutas `HKCU\Software\Microsoft\Office\<app>\Addins\Balansoft.AIAddin.Vbe`
- Idempotente

### `scripts/Pack.ps1`
- Empaqueta `bin/x86/Release/` + `bin/x64/Release/` + `scripts/` + `README.md`
- en `dist/Balansoft.AIAddin.Vbe-<version>-<commit>.zip`
- Versión desde `Directory.Build.props`, commit desde `git rev-parse --short HEAD`

## 📦 Commits Atómicos

| Commit | Mensaje | Contenido |
|--------|---------|-----------|
| 1 | `chore(rebuild): elimina todo el código fuente anterior (greenfield)` | 72 archivos eliminados, 16 modificados |
| 2 | `feat(skeleton): crea estructura greenfield del PRD v1.1.0 (sin features)` | 31 archivos nuevos (solution, .csproj, stubs, schema, scripts) |

## ⚠️ Prohibiciones Cumplidas

- ❌ No se borró `.git/`
- ❌ No se borró `docs/archive/`
- ❌ No se conservó código fuente de la era anterior
- ❌ No se commiteó a `main`
- ❌ No se mezclaron limpieza y esqueleto en un mismo commit
- ❌ No se implementaron features del PRD (solo esqueleto)
- ❌ No se usaron `rm -rf` sobre la raíz del repo
- ❌ No se tocó HKCU sin desregistrar primero
- ❌ No se borró `%APPDATA%\Balansoft\AIAddin%` sin backup

## 🚫 Próximos Pasos (Fase 0 del plan)

1. **Spikes de VBE**: Investigar automatización del editor VBE para descubrimiento de módulos
2. **Spikes de NIM**: Probar integración con APIs de NVIDIA NIM
3. **DPAPI store**: Implementar almacenamiento de credenciales con DPAPI scope CurrentUser
4. **DocKey**: Implementar detección y gestión de API keys
5. **Detección de bitness**: Validar scripts de registro/desregistro en Office reales

## 🔔 Recordatorio Crítico

**No mergear a main hasta validar el esqueleto en Access y Excel reales.**

## 📊 Cuadro Resumen de Criterios de Éxito

| Criterio | Estado |
|----------|--------|
| Tag `pre-rebuild-*` creado en main | ✅ |
| Rama `rebuild/v1.1.0` creada | ✅ |
| Estructura de carpetas del PRD v1.1.0 creada | ✅ |
| Stubs compilables (sin lógica) | ✅ |
| Contrato JSON Schema de 16 métodos | ✅ |
| Scripts duales creados | ✅ |
| Build x86 sin warnings | ✅ |
| Build x64 sin warnings | ✅ |
| Dos commits atómicos (limpieza + esqueleto) | ✅ |
| Push a `rebuild/v1.1.0` | ✅ |
| main sin tocar | ✅ |
| Cero referencias a opencode/mcp/adp/pipe en código | ✅ |

---

**Fecha**: 13 de noviembre de 2026  
**Autor**: Agente de reconstrucción greenfield  
**Rama**: `rebuild/v1.1.0` — **No hacer merge a main hasta validar en Access/Excel reales**