# Balansoft AI Add-in para VBE (Access + Excel) - PRD v1.1.0

## Producto
COM Add-in para Microsoft Access 2010+ y Excel 2010+, en x86 y x64.
Integra NVIDIA NIM en el editor VBE con terminal embebida.

## Arquitectura
- **Bridge**: JSON-RPC 2.0 sobre Named Pipe (sin MCP, sin CLI opencode)
- **Cliente NIM**: HTTP/1.1 SSE con streaming
- **Almacén de credenciales**: DPAPI scope CurrentUser
- **Historial**: Por documento en `%APPDATA%\Balansoft\AIAddin\history\`

## Features (planeadas)
- 6 métodos RPC VBA (comunes a ambos hosts)
- 6 métodos RPC Access read-only
- 4 métodos RPC Excel read-only
- Cliente NIM embebido (HTTP/1.1 SSE)
- API key en DPAPI (scope CurrentUser)
- Historial por documento

## Estado actual
- Esqueleto greenfield en reconstrucción (sin features implementadas)
- Build x86 y x64 sin warnings (TreatWarningsAsErrors=true)
- Estructura de carpetas y stubs compilables creados

## Requisitos
- .NET Framework 4.8
- Office 2010+
- Windows 7 SP1+
- API key de NVIDIA NIM (variable de entorno NIM_API_KEY)

## Documentación relacionada
- `docs/archive/PRD-v0.1.0.md` - Documentación de la era anterior (histórico)
- `docs/archive/` - Otros documentos históricos (ADR, CHANGELOG, etc.)