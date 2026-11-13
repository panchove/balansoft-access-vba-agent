# PRD — Balansoft AI Add-in para VBA (Access + Excel)

---

```
version: 1.1.0
date: 2026-11-13
status: draft
iso_standard: [29148, 25010, 12207]
supersedes: PRD v0.1.0 (2025-10-15) y PRD v1.0.0 (2026-11-13)
tags: [product, requirements, office-addin, access, excel, vba, nvidia-nim]
dependencies: [NVIDIA NIM API, .NET Framework 4.8, Microsoft Office 2010+]
conflicts_with: []
reviewed_by: [pendiente]
```

**Producto:** Complemento COM (COM Add-in) para Microsoft Office que integra **Nvidia NIM** directamente en el editor de VBA (VBE) de **Access y Excel**.

**ProgID:** `Balansoft.AIAddin.Vbe`
**CLSID:** `{pendiente-asignar-en-build}`
**Estado:** En definición (1.1.0 draft)
**Hosts soportados:** Access 2010+, Excel 2010+

---

## 1. Propósito

Dotar a los editores VBA de **Access** y **Excel** (versiones 2010 en adelante, arquitecturas x86 y x64) de capacidades de IA conversacional y automatización de código **sin dependencias externas** (sin CLI, sin MCP, sin servidores HTTP locales). El add-in expone el VBE al modelo NIM mediante streaming SSE y tool calls, con una terminal integrada en el propio editor, y permite **consultar en modo lectura** los objetos de Access y Excel para dar contexto al modelo.

## 2. Problema

- El mantenimiento de VBA en Access y Excel es costoso, repetitivo y propenso a errores.
- Las arquitecturas previas basadas en `opencode` (CLI + servidor HTTP + MCP bridge) introducían complejidad operativa, un punto de fallo adicional y actualizaciones desacopladas.
- El usuario necesita **un solo binario**, **una sola API key**, un **modelo fijo** y funcionamiento offline salvo la llamada a NIM.
- El modelo necesita **contexto del host** (qué tablas, consultas, formularios, hojas o rangos existen) para dar respuestas útiles, no genéricas.

## 3. Solución

Un COM Add-in que:

1. Se registra en **HKCU** (sin privilegios de administrador) bajo las rutas de **Access** y **Excel**, y se carga en ambas aplicaciones.
2. Expone un **bridge JSON-RPC 2.0** en proceso (interfaz C#) con:
   - **6 operaciones sobre módulos VBA** (comunes a ambos hosts).
   - **6 operaciones de lectura sobre objetos de Access** (solo cuando host = Access).
   - **4 operaciones de lectura sobre objetos de Excel** (solo cuando host = Excel).
3. Incluye un **cliente NIM embebido** (`BlsNimClient`): HTTP/1.1 streaming SSE a `https://integrate.api.nvidia.com/v1/chat/completions`, con soporte de tool calls y abort.
4. Ofrece una **terminal WinForms** (`BlsNimTerminal`) alojada en una ventana propiedad del VBE, accesible desde **Tools → "NIM Terminal"**.
5. Almacena la **API key con DPAPI** (`BlsSecureStore`), cifrada y atada al usuario, sin texto plano en disco.
6. Persiste el **historial por documento/proyecto** (`BlsChatHistory`) en JSON bajo `%APPDATA%\Balansoft\AIAddin\history\`.
7. Detecta el **host en `OnConnection`** (`Access.Application` vs `Excel.Application`) y adapta el comportamiento y los métodos RPC disponibles.

## 4. Alcance

### 4.1 Incluido en MVP (v1.0)

- **Hosts:** Access 2010–365 y Excel 2010–365.
- **Arquitecturas:** x86 y x64 (dos binarios, mismo código fuente).
- **Terminal NIM** embebida en el VBE de ambos hosts.
- **Bridge JSON-RPC** con:
  - **6 métodos VBA** (comunes): `vba.list_modules`, `vba.get_module`, `vba.create_module`, `vba.write_module`, `vba.delete_module`, `vba.get_selection`.
  - **6 métodos Access read-only** (solo host Access): `access.list_tables`, `access.list_queries`, `access.list_forms`, `access.list_reports`, `access.list_macros`, `access.get_table_schema`.
  - **4 métodos Excel read-only** (solo host Excel): `excel.list_workbooks`, `excel.list_worksheets`, `excel.list_names`, `excel.get_range`.
- **Contexto del editor**: módulo activo y selección actual.
- **Contexto del host**: el modelo puede consultar el catálogo de objetos del host activo vía tool calls de lectura.
- **Cliente NIM** streaming (chat/completions, tool calls, abort, timeout 120 s).
- **Detección de host** en `OnConnection` con `TypeOf`.
- **Registro HKCU dual** (Access + Excel) vía `RegisterAddin.ps1` / `UnregisterAddin.ps1`.
- **Empaquetado distribuible** (`Pack.ps1`) con ambos binarios y scripts.
- **API key en DPAPI** (scope `CurrentUser`), prompt si no existe.
- **Modelo fijo** `nvidia/nemotron-3.5-lightning-30b-a3b` en código.
- **Historial persistente** por proyecto/documento.
- **Logger** con rotación 7 días, captura global de excepciones, versión+commit en primera línea.
- **Textos en español** (i18n vía `.resx` preparado para inglés).
- **Confirmación explícita del usuario** para toda operación de escritura VBA (`create_module`, `write_module`, `delete_module`).

### 4.2 Excluido del MVP

- **Operaciones de escritura sobre objetos de Access** (crear/modificar/borrar tablas, queries, formularios, informes, macros, ribbons, ADP, CommandBars).
- **Operaciones de escritura sobre objetos de Excel** (crear/modificar/borrar workbooks, worksheets, ranges, charts, names).
- **Selección de modelo/proveedor en UI** (modelo fijo en código).
- **Panel de configuración** (solo prompt de API key).
- **Autocompletado inline** en el editor VBE.
- **Chat multi-sesión concurrente** (una terminal por host a la vez).
- **Word, PowerPoint, Outlook y otras aplicaciones Office.**
- **Proveedores alternativos** (OpenAI, Anthropic, modelos locales).
- **Textos en inglés** (preparado vía resx, no entregado en v1.0).

## 5. Objetivos de éxito

| Objetivo                            | Métrica                                              | Umbral        |
|-------------------------------------|------------------------------------------------------|---------------|
| Velocidad en tareas VBA repetitivas | Reducción de tiempo medido                           | ≥ 30 %        |
| Adopción interna                    | Proyectos cliente en uso a 3 meses                   | ≥ 2           |
| Fiabilidad de carga                 | Fallos de carga en arranque Access/Excel             | 0             |
| Seguridad de credenciales           | API key en disco plano                               | 0 ocurrencias |
| Calidad de respuestas               | Respuestas aplicables sin retoques mayores           | ≥ 80 %        |
| Simplicidad operativa               | Dependencias runtime externas                        | 0             |
| Cobertura de hosts                  | Access x86/x64 + Excel x86/x64                       | 4/4           |
| Contexto del host                   | Consultas de lectura exitosas sobre objetos del host | ≥ 95 %        |

## 6. Historias de usuario

| ID    | Historia                                                                                                                              | Prioridad | FR asociados        |
|-------|---------------------------------------------------------------------------------------------------------------------------------------|-----------|---------------------|
| US-01 | Como desarrollador VBA, quiero abrir "NIM Terminal" desde Tools del VBE (Access o Excel) y pedir "crea módulo Utils con función Suma" | P0        | FR-01, FR-02, FR-05 |
| US-02 | Como desarrollador, quiero seleccionar código en el editor y que NIM lo vea para refactorizar o explicar                              | P0        | FR-03               |
| US-03 | Como desarrollador, quiero que NIM cree, lea, escriba y borre módulos VBA mediante tool calls                                         | P0        | FR-04, FR-09        |
| US-04 | Como desarrollador de Access, quiero preguntar "¿qué tablas tiene esta base?" y que NIM las liste                                     | P0        | FR-11               |
| US-05 | Como desarrollador de Access, quiero que NIM vea el esquema de una tabla para generar código VBA que la use                           | P0        | FR-11               |
| US-06 | Como desarrollador de Excel, quiero preguntar "¿qué hojas tiene este libro?" y que NIM las liste                                      | P0        | FR-11               |
| US-07 | Como desarrollador de Excel, quiero que NIM vea el contenido de un rango para generar código VBA que lo procese                       | P0        | FR-11               |
| US-08 | Como usuario, quiero recibir errores reales (nunca un "hecho" falso) cuando falla COM o NIM                                           | P0        | FR-12               |
| US-09 | Como usuario, quiero guardar la API key una sola vez (DPAPI) y no volver a introducirla                                               | P0        | FR-08               |
| US-10 | Como usuario, quiero que mi conversación se restaure al reabrir el proyecto                                                           | P0        | FR-10               |
| US-11 | Como usuario, quiero que el add-in funcione igual en Access y en Excel                                                                | P0        | FR-13               |
| US-12 | Como usuario, quiero cancelar una respuesta en curso                                                                                  | P1        | FR-02               |

## 7. Requisitos funcionales

### 7.1 Ciclo de vida y carga

| ID    | Requisito                                                                                                                                                                                       | Prioridad |
|-------|-------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|-----------|
| FR-01 | Carga en `OnStartupComplete`, limpieza en `OnDisconnection`/`OnBeginShutdown`. Tolerante a `COMException` y a `VBE == null`. Registro de errores sin abortar el host.                           | P0        |
| FR-13 | Detección de host en `OnConnection` mediante `TypeOf application Is Access.Application` / `Excel.Application`. Almacenamiento de referencia tipada. Comportamiento VBE idéntico en ambos hosts. | P0        |
| FR-14 | Registro HKCU en **ambas** rutas: `Software\Microsoft\Office\Access\Addins\Balansoft.AIAddin.Vbe` y `Software\Microsoft\Office\Excel\Addins\Balansoft.AIAddin.Vbe`. `LoadBehavior = 3`.         | P0        |

### 7.2 Terminal y UI

| ID    | Requisito                                                                                                                                                   | Prioridad |
|-------|-------------------------------------------------------------------------------------------------------------------------------------------------------------|-----------|
| FR-02 | Terminal WinForms (TextBox + ListView) en ventana propiedad del VBE. Cliente NIM streaming SSE. Tool calls. Abort. Render incremental con throttle ≤ 60 ms. | P0        |
| FR-05 | Menú **Tools → "NIM Terminal"** en el VBE de ambos hosts. Etiquetas en español vía `.resx`.                                                                 | P1        |
| FR-15 | Indicador visual de "generando" y botón **Abort** habilitado durante streaming.                                                                             | P1        |

### 7.3 Contexto del editor

| ID    | Requisito                                                                                                                                                                   | Prioridad |
|-------|-----------------------------------------------------------------------------------------------------------------------------------------------------------------------------|-----------|
| FR-03 | Obtener módulo activo (`VBE.ActiveCodePane.CodeModule`) y selección (`CodePane.GetSelection`) de forma segura, con fallback si no hay módulo activo. Marshaling al hilo UI. | P0        |

### 7.4 Bridge RPC — métodos VBA (comunes a ambos hosts)

| ID    | Requisito                                                                                                                                 | Prioridad |
|-------|-------------------------------------------------------------------------------------------------------------------------------------------|-----------|
| FR-04 | Bridge JSON-RPC 2.0 **en proceso** (interfaz C#) con los **6 métodos VBA** de §7.5. Sin Named Pipe. Contrato versionado con JSON Schema.  | P0        |
| FR-09 | Cliente NIM con tool calls que invocan el bridge. Timeout de tool call: 30 s. Errores propagados como `tool_result` con código y mensaje. | P0        |

### 7.5 Catálogo de métodos RPC — VBA (comunes)

| Método              | Parámetros                                | Retorno                                                | Escribe | Descripción                                     |
|---------------------|-------------------------------------------|--------------------------------------------------------|---------|-------------------------------------------------|
| `vba.list_modules`  | —                                         | `[{name, type, lineCount}]`                            | No      | Lista módulos del proyecto VBA activo           |
| `vba.get_module`    | `{name}`                                  | `{name, code}`                                         | No      | Devuelve el código completo del módulo          |
| `vba.create_module` | `{name, type: "standard"\|"class"}`       | `{name}`                                               | Sí      | Crea un módulo nuevo (falla si existe)          |
| `vba.write_module`  | `{name, code, mode: "replace"\|"append"}` | `{name, linesWritten}`                                 | Sí      | Escribe código en el módulo                     |
| `vba.delete_module` | `{name}`                                  | `{deleted: true}`                                      | Sí      | Elimina el módulo (requiere confirmación en UI) |
| `vba.get_selection` | —                                         | `{module, startLine, startCol, endLine, endCol, text}` | No      | Devuelve la selección actual del editor         |

**Reglas del contrato:**
- Todos los métodos devuelven `{ok: true, result}` o `{ok: false, error: {code, message, category}}`.
- Categorías de error: `AuthError`, `NetworkError`, `RateLimit`, `BridgeError`, `ComError`, `VbeNullError`, `HostNotAvailableError`, `ValidationError`.
- Toda operación de escritura (`create_module`, `write_module`, `delete_module`) requiere **confirmación explícita del usuario** en la terminal antes de ejecutarse.
- Sanitización de `name`: solo `[A-Za-z_][A-Za-z0-9_]{0,30}`.

### 7.6 Catálogo de métodos RPC — Access (read-only, solo host Access)

| Método                    | Parámetros               | Retorno                                                                             | Descripción                                       |
|---------------------------|--------------------------|-------------------------------------------------------------------------------------|---------------------------------------------------|
| `access.list_tables`      | `{includeSystem?: bool}` | `[{name, recordCount?}]`                                                            | Lista tablas (excluye `MSys*` y `~*` por defecto) |
| `access.list_queries`     | `{includeSystem?: bool}` | `[{name, type}]`                                                                    | Lista consultas                                   |
| `access.list_forms`       | —                        | `[{name, hasCodeModule}]`                                                           | Lista formularios                                 |
| `access.list_reports`     | —                        | `[{name, hasCodeModule}]`                                                           | Lista informes                                    |
| `access.list_macros`      | —                        | `[{name}]`                                                                          | Lista macros                                      |
| `access.get_table_schema` | `{name}`                 | `{name, fields: [{name, type, size, required}], indexes: [{name, fields, unique}]}` | Esquema de una tabla                              |

**Reglas:**
- Todos son **read-only**. No crean, modifican ni borran nada.
- Si host ≠ Access, devuelven `{ok: false, error: {category: "HostNotAvailableError"}}`.
- `access.list_tables` con `includeSystem=true` solo si el usuario lo pide explícitamente.
- Excluye objetos con prefijo `MSys`, `~`, `USys`.

### 7.7 Catálogo de métodos RPC — Excel (read-only, solo host Excel)

| Método                  | Parámetros                                                    | Retorno                         | Descripción                                             |
|-------------------------|---------------------------------------------------------------|---------------------------------|---------------------------------------------------------|
| `excel.list_workbooks`  | —                                                             | `[{name, path, isSaved}]`       | Lista libros abiertos                                   |
| `excel.list_worksheets` | `{workbook?}`                                                 | `[{name, index, visible}]`      | Lista hojas del libro activo (o indicado)               |
| `excel.list_names`      | `{workbook?}`                                                 | `[{name, refersTo}]`            | Lista nombres definidos                                 |
| `excel.get_range`       | `{workbook?, worksheet, range, maxRows?: int, maxCols?: int}` | `{values: [[...]], rows, cols}` | Devuelve valores del rango (límite 100×100 por defecto) |

**Reglas:**
- Todos son **read-only**.
- Si host ≠ Excel, devuelven `{ok: false, error: {category: "HostNotAvailableError"}}`.
- `excel.get_range` limita por defecto a **100 filas × 100 columnas** para evitar respuestas gigantes; el modelo puede pedir más con `maxRows`/`maxCols` hasta un máximo duro de **1000×100**.
- No incluye fórmulas, solo valores. Fórmulas vía `get_range` con `includeFormulas=true` (futuro, fuera de v1.0).

### 7.8 Seguridad y credenciales

| ID    | Requisito                                                                                                                                                                                               | Prioridad |
|-------|---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|-----------|
| FR-08 | `BlsSecureStore` con DPAPI scope `CurrentUser`. Prompt WinForms enmascarado si no existe key. Validación de la key contra NIM antes de guardarla. Redacción de la key en logs (nunca aparece en texto). | P0        |

### 7.9 Persistencia

| ID    | Requisito                                                                                                                                                                                                                                                                                                     | Prioridad |
|-------|---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|-----------|
| FR-10 | `BlsChatHistory`: JSON versionado por proyecto/documento en `%APPDATA%\Balansoft\AIAddin\history\{docKey}.json`. `docKey` = hash SHA-256 de (host + ruta del documento). Límite 5 MB por archivo con rotación a `.bak`. Recuperación ante JSON corrupto (renombrar y empezar vacío). Carga al abrir terminal. | P0        |

### 7.10 Errores y observabilidad

| ID    | Requisito                                                                                                                                                                                       | Prioridad |
|-------|-------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|-----------|
| FR-12 | Errores reales propagados con categoría y mensaje original. Nunca silenciar fallos COM/NIM.                                                                                                     | P0        |
| FR-07 | Logger diario con rotación 7 días. Captura global de excepciones. Primera línea con versión + commit. Nivel configurable vía `app.config`. Correlation ID entre prompt → tool call → respuesta. | P1        |

### 7.11 Contexto del host en el prompt

| ID    | Requisito                                                                                                                                                                                                                                                                                                                   | Prioridad |
|-------|-----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|-----------|
| FR-11 | El system prompt incluye, si el host lo permite, un **resumen del catálogo de objetos** obtenido vía los métodos read-only (`access.list_*`, `excel.list_*`) para que el modelo tenga contexto sin necesidad de un tool call explícito. El resumen se refresca al abrir la terminal y tras cada operación de escritura VBA. | P0        |

## 8. Requisitos no funcionales

### 8.1 Compatibilidad

- **Aplicaciones:** Access 2010, 2013, 2016, 2019, 2021, 2024 y Microsoft 365 Apps; Excel 2010, 2013, 2016, 2019, 2021, 2024 y Microsoft 365 Apps.
- **Arquitecturas:** x86 y x64. Dos binarios por build (`Balansoft.AIAddin.Vbe.x86.dll`, `Balansoft.AIAddin.Vbe.x64.dll`). El script de registro detecta la bitness de Office y registra el binario correcto.
- **Sistema operativo mínimo:** Windows 7 SP1 (con .NET Framework 4.8 instalado).
- **Runtime:** .NET Framework 4.8. El instalador/script verifica su presencia y aborta con mensaje claro si falta.
- **Office XP/Vista:** no soportado (fuera del alcance por requisito de .NET 4.8).
- **Sin PIAs:** enlace tardío con `dynamic` para `Application`, `VBE`, `CodeModule`, `CurrentDb`, `Workbooks`, `Worksheets`.

### 8.2 Rendimiento

- UI no bloqueante: NIM y bridge en background thread; marshaling al hilo UI antes de tocar VBE o el modelo de objetos del host.
- Latencia de primer token objetivo: ≤ 3 s en condiciones normales de red.
- Throughput de render: chunks agregados cada ≤ 60 ms.
- Timeout NIM: 120 s por petición. Timeout bridge: 30 s por tool call.
- `excel.get_range`: respuesta ≤ 2 MB; truncar si excede.
- `access.list_tables` con `recordCount`: solo si el usuario lo pide (puede ser costoso en tablas grandes).

### 8.3 Calidad de código

- C# .NET Framework 4.8, `LangVersion 10`, `Nullable=annotations`, `TreatWarningsAsErrors`, analizadores CA activos vía `.editorconfig`.
- Sin warnings en build Release para x86 y x64.
- Cobertura de tests unitarios ≥ 70 % en capas Core, Helpers, bridge y HostIntegration.

### 8.4 Seguridad

- API key exclusivamente en DPAPI `CurrentUser`. Cero ocurrencias en disco plano, logs o memoria serializada.
- Bridge en proceso: sin superficie de red ni Named Pipe. No accesible desde otros procesos.
- Sanitización de nombres de módulo y validación de tipos en cada método RPC.
- Confirmación explícita del usuario para operaciones destructivas (`delete_module`, `write_module` con `mode=replace`).
- **Métodos read-only del host no requieren confirmación**, pero se registran en log con correlation ID.
- `access.get_table_schema` y `excel.get_range` limitan tamaño de respuesta para evitar exfiltración masiva accidental.

### 8.5 Testing

- **Unitarios sin Office:** mocks de `VBE`, `CodeModule`, `Application`, `CurrentDb`, `Workbook` (`MockVbe`, `FakeVbeCom`, `FakeHostApp`, `FakeAccessDb`, `FakeExcelWorkbook`).
- **Contrato del bridge:** JSON Schema validado por tests para los 16 métodos.
- **Integración NIM:** servidor SSE fake reproducible en CI (sin API key real).
- **Integración manual:** matriz mínima Access 2010 x86, Access 365 x64, Excel 2016 x64, Excel 365 x86. Verificar que los métodos del host equivocado devuelven `HostNotAvailableError`.

### 8.6 Observabilidad

- Logger rotativo 7 días, nivel configurable.
- Correlation ID por turno de conversación.
- Redacción automática de secretos.

## 9. Arquitectura

```mermaid
graph TB
    subgraph Addin[Balansoft.AIAddin.Vbe]
        Core[Core/]
        Host[HostIntegration/]
        VBE[VbeIntegration/]
        UI[UI/]
        Reg[Registration/]
        Help[Helpers/]
    end

    Core -->|BalansoftConnect, BlsBridgeServer| VBE
    Core -->|BlsHostDetector| Host
    Core -->|BlsAddinRegistrar| Reg
    Host -->|AccessIntegration read-only| AccApp[(Access.Application)]
    Host -->|ExcelIntegration read-only| XlApp[(Excel.Application)]
    VBE -->|BlsVbeService| Host
    UI -->|BlsNimTerminal, BlsNimClient| Core
    UI -->|BlsCodeWindowManager| VBE
    Help -.->|BlsSecureStore, BlsChatHistory| Core
    Help -.->|BlsVersion, BlsLogger| All[All Layers]
    UI -.->|HTTPS/1.1 SSE| NIM[(Nvidia NIM API)]
```

| Capa                         | Responsabilidad                                                                                                                                                                                                  |
|------------------------------|------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `Core/`                      | Ciclo de vida COM (`BalansoftConnect`), orquestador (`BalansoftAddin`), bridge server (`BlsBridgeServer`), constantes, excepciones.                                                                              |
| `HostIntegration/`           | `BlsHostDetector` (detección `TypeOf` en `OnConnection`), `AccessIntegration` (6 métodos read-only), `ExcelIntegration` (4 métodos read-only). Referencias tipadas a `Access.Application` / `Excel.Application`. |
| `VbeIntegration/`            | `BlsVbeService` (automatización VBE común), `BlsCodeWindowManager` (ventana propietaria), `BlsVbeMenuManager` (menú Tools).                                                                                      |
| `UI/`                        | `BlsNimTerminal` (WinForms: TextBox + ListView + Abort), `BlsNimClient` (HTTP/1.1 SSE a NIM).                                                                                                                    |
| `Registration/`              | `BlsAddinRegistrar`, `BlsRegistryHelper` (HKCU dual Access+Excel), detección de bitness.                                                                                                                         |
| `Helpers/`                   | `BlsSecureStore` (DPAPI), `BlsChatHistory` (persistencia), `BlsVersion`, `BlsLogger`, `BlsComHelper`, `BlsAssemblyResolver`.                                                                                     |
| `Properties/AssemblyInfo.cs` | Solo `ComVisible`, `Guid`, `InternalsVisibleTo` (versión en `Directory.Build.props`).                                                                                                                            |

## 10. Flujo de datos (prompt → respuesta)

```mermaid
sequenceDiagram
    participant User as Usuario
    participant Term as BlsNimTerminal
    participant Hist as BlsChatHistory
    participant Client as BlsNimClient
    participant NIM as Nvidia NIM API
    participant Bridge as BlsBridgeServer
    participant Host as Access/Excel Integration
    participant VBE as BlsVbeService

    User->>Term: Escribe prompt
    Term->>Hist: Añade mensaje + contexto (módulo, selección, catálogo host)
    Term->>Client: POST streaming /chat/completions
    Client->>NIM: HTTPS/1.1 SSE
    NIM-->>Client: Chunks (texto + tool_calls)
    Client-->>Term: Render incremental
    alt Tool call VBA (escritura)
        Client->>Term: Solicita confirmación
        Term-->>Client: Confirmado
        Client->>Bridge: JSON-RPC vba.*
        Bridge->>VBE: Operación sobre módulo
        VBE-->>Bridge: Resultado
        Bridge-->>Client: Resultado tool
        Client->>NIM: tool_result
    else Tool call Access/Excel (lectura)
        Client->>Bridge: JSON-RPC access.* / excel.*
        Bridge->>Host: Consulta read-only
        Host-->>Bridge: Resultado
        Bridge-->>Client: Resultado tool
        Client->>NIM: tool_result
    end
    NIM-->>Client: Respuesta final
    Client-->>Term: Texto final
    Term->>Hist: Persiste conversación
```

## 11. Criterios de aceptación del MVP

1. Access 2010/2016/365 (x86 y x64) carga el add-in sin errores.
2. Excel 2010/2016/365 (x86 y x64) carga el add-in sin errores.
3. Tools → "NIM Terminal" abre la terminal WinForms en ventana propiedad del VBE en ambos hosts.
4. La terminal envía un prompt a NIM con streaming y renderiza la respuesta en vivo.
5. NIM invoca tool calls a los **6 métodos VBA** del §7.5 correctamente.
6. NIM invoca tool calls a los **6 métodos Access read-only** del §7.6 correctamente cuando host = Access.
7. NIM invoca tool calls a los **4 métodos Excel read-only** del §7.7 correctamente cuando host = Excel.
8. Los métodos del host equivocado devuelven `HostNotAvailableError` y no se ejecutan.
9. El contexto (módulo activo + selección + catálogo del host) se envía y el modelo lo usa.
10. El historial persiste por documento y se restaura al reabrir la terminal.
11. La API key se guarda en DPAPI tras el primer prompt y no se vuelve a pedir.
12. Las operaciones de escritura VBA piden confirmación explícita en la UI.
13. Los errores COM/NIM llegan como error con categoría, nunca como éxito.
14. El logger rota 7 días y la primera línea incluye versión + commit.
15. El bridge se inicia en `OnStartupComplete` y se detiene en shutdown.
16. **Cero referencias a `opencode`, MCP, Named Pipe o ADP en código y configuración.**
17. `excel.get_range` respeta el límite 1000×100 y trunca por encima de 2 MB.
18. `access.list_tables` excluye `MSys*`, `~*` y `USys*` por defecto.

## 12. Supuestos y restricciones

**Supuestos:**
- El usuario tiene conexión a internet para NIM.
- El usuario tiene permisos para escribir en `HKCU` y `%APPDATA%`.
- Office está instalado en la misma arquitectura que el binario registrado.
- La API key de NIM es válida y tiene cuota disponible.
- El documento/proyecto está guardado en disco (para derivar `docKey`).

**Restricciones:**
- .NET Framework 4.8 es obligatorio; Windows XP/Vista quedan fuera.
- No se soportan Word, PowerPoint, Outlook ni otras aplicaciones Office en v1.0.
- El modelo es fijo; no hay selector en UI.
- Una terminal por host simultáneamente.
- Operaciones de escritura sobre objetos del host quedan fuera de v1.0.

## 13. Riesgos

| Riesgo                                                         | Impacto | Mitigación                                                                                                           |
|----------------------------------------------------------------|---------|----------------------------------------------------------------------------------------------------------------------|
| Fragilidad del VBE en startup (`VBE == null`)                  | Alto    | Retry con backoff en `OnStartupComplete` + registro de evento diferido                                               |
| Diferencias de VBE entre 2010 y 365                            | Medio   | Spike de automatización VBE en versiones objetivo; tests manuales por versión                                        |
| .NET 4.8 ausente en Windows 7                                  | Medio   | Verificación en script de registro con mensaje claro                                                                 |
| `docKey` no estable                                            | Medio   | Hash SHA-256 de (host + ruta); documentar limitación                                                                 |
| Detección de bitness de Office incorrecta                      | Alto    | Leer registro (`Access\InstallRoot`, `Excel\InstallRoot`) y validar contra path real; test manual en 4 combinaciones |
| Modelo NIM ID inválido                                         | Alto    | Verificar `nvidia/nemotron-3.5-lightning-30b-a3b` contra catálogo NIM en spike previo                                |
| Confirmación de escritura olvidada en algún método             | Alto    | Test unitario que verifica que todo método con `escribe=true` exige confirmación                                     |
| `access.list_tables` con `recordCount` lento en tablas grandes | Medio   | `recordCount` opcional y off por defecto                                                                             |
| `excel.get_range` con rangos gigantes                          | Medio   | Límite duro 1000×100 + truncado a 2 MB                                                                               |
| Diferencias DAO/ADO entre Access 2010 y 365                    | Medio   | Spike de lectura de esquema en versiones objetivo                                                                    |
| Diferencias de `Workbook`/`Worksheet` entre Excel 2010 y 365   | Bajo    | API estable; tests manuales por versión                                                                              |

## 14. Glosario

- **VBE:** Visual Basic Editor, editor de VBA embebido en Access y Excel.
- **NIM:** NVIDIA Inference Microservices, API de inferencia de modelos.
- **SSE:** Server-Sent Events, mecanismo de streaming HTTP.
- **DPAPI:** Data Protection API de Windows, cifrado atado a usuario/máquina.
- **Tool call:** solicitud estructurada del modelo para ejecutar una operación.
- **Bridge RPC:** capa en proceso que expone operaciones VBA y de host al cliente NIM.
- **Host:** aplicación Office anfitriona (Access o Excel).
- **docKey:** identificador estable de documento para el historial.
- **Read-only:** operación que no modifica estado (solo lectura).
- **HostNotAvailableError:** error devuelto cuando se invoca un método de un host distinto al activo.

## 15. Matriz de trazabilidad

| Historia | FR                  | Criterio de aceptación |
|----------|---------------------|------------------------|
| US-01    | FR-01, FR-02, FR-05 | 1, 2, 3, 4             |
| US-02    | FR-03               | 9                      |
| US-03    | FR-04, FR-09        | 5, 12                  |
| US-04    | FR-11               | 6, 18                  |
| US-05    | FR-11               | 6                      |
| US-06    | FR-11               | 7                      |
| US-07    | FR-11               | 7, 17                  |
| US-08    | FR-12               | 13                     |
| US-09    | FR-08               | 11                     |
| US-10    | FR-10               | 10                     |
| US-11    | FR-13, FR-14        | 1, 2                   |
| US-12    | FR-02               | 4                      |

## 16. Plan de pruebas (resumen)

- **Unitarias:** Core, Helpers, contrato bridge (16 métodos), detección de host, sanitización, `HostNotAvailableError`.
- **Contrato:** JSON Schema de los 16 métodos validado en CI.
- **Integración NIM:** servidor SSE fake (sin API key real).
- **Integración host:** mocks de `CurrentDb` y `Workbook`; tests de límites en `get_range` y `list_tables`.
- **Manual por host/arquitectura:** Access 2010 x86, Access 365 x64, Excel 2016 x64, Excel 365 x86.
- **Seguridad:** verificación de que la API key no aparece en logs, historial ni memoria serializada.
- **Regresión:** que los métodos del host equivocado no se ejecutan.

## 17. Fuera de alcance explícito (v1.0)

- Operaciones de **escritura** sobre objetos de Access (crear/modificar/borrar tablas, queries, formularios, informes, macros, ribbons, ADP, CommandBars).
- Operaciones de **escritura** sobre objetos de Excel (crear/modificar/borrar workbooks, worksheets, ranges, charts, names).
- Word, PowerPoint, Outlook y otras aplicaciones.
- Selección de modelo o proveedor en UI.
- Autocompletado inline en el editor.
- Múltiples sesiones concurrentes.
- Textos en inglés.
- Modelos locales o proveedores alternativos.
- Fórmulas en `excel.get_range` (solo valores en v1.0).

---

**Fin del PRD v1.1.0**

---

## Resumen de cambios respecto a v1.0.0

| Cambio              | Detalle                                                          |
|---------------------|------------------------------------------------------------------|
| **Añadido**         | 6 métodos Access read-only (§7.6)                                |
| **Añadido**         | 4 métodos Excel read-only (§7.7)                                 |
| **Añadido**         | FR-11: contexto del host en el system prompt                     |
| **Añadido**         | 4 historias de usuario (US-04 a US-07)                           |
| **Añadido**         | 6 criterios de aceptación nuevos (6, 7, 8, 17, 18 y ajuste de 9) |
| **Añadido**         | 4 riesgos nuevos                                                 |
| **Añadido**         | `HostNotAvailableError` como categoría de error                  |
| **Añadido**         | Límites de seguridad en `get_range` y `list_tables`              |
| **Mantenido fuera** | Operaciones de **escritura** sobre objetos del host (v1.1/v1.2)  |
| **Mantenido fuera** | ADP, CommandBars, Ribbon (legacy, ruido de alcance)              |

El MVP ahora cubre el **80 % del valor conversacional** (el modelo "ve" la base de datos y el libro) con **el 20 % del riesgo** (todo read-only, sin escrituras destructivas sobre datos del usuario).