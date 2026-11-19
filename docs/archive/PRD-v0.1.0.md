# PRD v0.1.0 - Arquitectura anterior

## Contexto
El producto original dependía de `opencode` (CLI + servidor HTTP + MCP bridge) → complejidad operativa, punto de fallo extra, actualizaciones desacopladas.

## Arquitectura anterior
- Servidor HTTP + bridge sobre Named Pipe (`\\.\pipe\balansoft-opencode`)
- 10 operaciones: 7 para módulos VBA y 3 de solo lectura para objetos Access
- Cliente NIM externo, no embebido
- Registro en registry (HKLM/HKCU)
- Estructura de solución .slnx con proyectos .csproj individuales

## Estado
Migrado a PRD v1.1.0 - reconstrucción greenfield. Ver `docs/PRD-v1.1.0.md`.