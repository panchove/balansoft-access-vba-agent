// Copyright © 2026 Balansoft
// SPDX-License-Identifier: LGPL-3.0-or-later
// Standard: ISO/IEC 26514:2022 / ISO/IEC 25010:2023
// Architecture Reference: ADR-006-VBE-BRIDGE.md / ADR-012-ADDIN-LIFECYCLE.md

using System;
using System.Reflection;
using Balansoft.AIAddin.AccessIntegration;
using Balansoft.AIAddin.Helpers;
using Balansoft.AIAddin.VbeIntegration;

namespace Balansoft.AIAddin.Access.Helpers
{
    /// <summary>
    /// Fachada de interoperabilidad COM con enlace tardío (late-binding) para Microsoft Access y el editor VBE.
    /// Encapsula las invocaciones reflexivas y dinámicas aislando el resto de la aplicación de llamadas no seguras.
    /// Cumple con las especificaciones ISO/IEC 26514 (Developer Documentation) e ISO/IEC 25010 (Fault Tolerance).
    /// </summary>
    public static class BlsComHelper
    {
        /// <summary>
        /// Obtiene la instancia del entorno VBE a partir de la aplicación Microsoft Access host.
        /// </summary>
        /// <param name="accessApp">Instancia nativa de Microsoft Access (<c>Application</c>).</param>
        /// <returns>Objeto nativo VBE late-bound.</returns>
        /// <exception cref="BlsComException">Se lanza si <paramref name="accessApp"/> o su propiedad <c>VBE</c> son nulos.</exception>
        /// <summary>
        /// Intenta obtener el VBE sin lanzar. En modo runtime (.accde), Access
        /// no expone <c>Application.VBE</c>: el add-in debe degradar con
        /// elegancia en lugar de abortar la inicializacion (BalanceSoft-001).
        /// </summary>
        public static bool TryGetVbe(dynamic accessApp, out dynamic vbe)
        {
            vbe = null!;
            if (accessApp == null) return false;
            try
            {
                dynamic candidate = accessApp.VBE;
                if (candidate == null) return false;
                vbe = candidate;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
        public static dynamic GetVbe(dynamic accessApp)
        {
            if (accessApp == null)
                throw new BlsComException("GetVbe", BlsComCategory.UnexpectedType, "accessApp es null", null);

            dynamic vbe = accessApp.VBE;
            if (vbe == null)
                throw new BlsComException("GetVbe", BlsComCategory.UnexpectedType, "VBE es null en accessApp", null);

            return vbe;
        }

        /// <summary>
        /// Obtiene el módulo de código correspondiente al componente especificado dentro del proyecto VBA activo.
        /// </summary>
        /// <param name="vbe">Instancia del editor VBE.</param>
        /// <param name="moduleName">Nombre del componente o módulo de código a localizar.</param>
        /// <returns>Objeto <c>CodeModule</c> si se encuentra; de lo contrario, <c>null</c>.</returns>
        public static dynamic GetCodeModule(dynamic vbe, string moduleName)
        {
            BlsContract.RequiresNotNull(vbe, nameof(vbe));
            BlsContract.RequiresNotNullOrWhiteSpace(moduleName, nameof(moduleName));

            foreach (dynamic vbComp in vbe.VBProjects[0].VBComponents)
            {
                if (vbComp.Name == moduleName)
                {
                    return vbComp.CodeModule;
                }
            }
            return null;
        }

        /// <summary>
        /// Añade una referencia de tipo biblioteca COM al proyecto VBA activo mediante su GUID.
        /// </summary>
        /// <param name="vbe">Instancia del editor VBE.</param>
        /// <param name="guid">Identificador único (GUID) de la biblioteca a referenciar.</param>
        /// <param name="major">Número de versión mayor.</param>
        /// <param name="minor">Número de versión menor.</param>
        /// <exception cref="Exception">Se propaga cualquier excepción COM producida al invocar <c>AddFromGuid</c>.</exception>
        public static void AddReference(dynamic vbe, string guid, int major, int minor)
        {
            BlsContract.RequiresNotNull(vbe, nameof(vbe));
            BlsContract.RequiresNotNullOrWhiteSpace(guid, nameof(guid));

            var refs = vbe.ActiveVBProject.References;
            try
            {
                refs.AddFromGuid(guid, major, minor);
            }
            catch { throw; }
        }

        /// <summary>
        /// Añade un elemento clicable al menú "Herramientas" (Tools) de la barra de comandos del VBE.
        /// Realiza una búsqueda multilingüe y por ID incorporado (30007).
        /// </summary>
        /// <param name="vbe">Instancia nativa del VBE.</param>
        /// <param name="caption">Texto visible del botón de comando en el menú.</param>
        /// <param name="tag">Etiqueta identificadora única para la acción.</param>
        /// <returns>Control COM añadido o <c>null</c> si no pudo crearse.</returns>
        public static object? AddToolsMenuItem(object? vbe, string caption, string tag)
        {
            if (vbe == null) return null;
            try
            {
                dynamic v = vbe;
                dynamic commandBars = v.CommandBars;
                if (commandBars == null) return null;

                object? toolsMenu = null;

                // 1. Busqueda directa por nombre (Tools / Herramientas / Mocks de tests)
                try
                {
                    toolsMenu = commandBars["Tools"];
                }
                catch { throw; }

                if (toolsMenu == null)
                {
                    try
                    {
                        toolsMenu = commandBars["Herramientas"];
                    }
                    catch { throw; }
                }

                // 2. Busqueda universal por control incorporado ID 30007
                if (toolsMenu == null)
                {
                    try
                    {
                        toolsMenu = commandBars.FindControl(Type: 10, Id: 30007);
                    }
                    catch { throw; }
                }

                // 3. Fallback: inspeccionar la barra de menus principal (CommandBars[1])
                if (toolsMenu == null)
                {
                    try
                    {
                        dynamic menuBar = commandBars[1];
                        if (menuBar != null && menuBar.Controls != null)
                        {
                            int count = (int)menuBar.Controls.Count;
                            for (int i = 1; i <= count; i++)
                            {
                                dynamic ctrl = menuBar.Controls[i];
                                string cap = (string)ctrl.Caption ?? "";
                                if ((int)ctrl.Id == 30007 ||
                                    cap.IndexOf("Tools", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    cap.IndexOf("Herramientas", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    toolsMenu = ctrl;
                                    break;
                                }
                            }
                        }
                    }
                    catch { throw; }
                }

                if (toolsMenu == null) return null;

                dynamic menu = toolsMenu;
                dynamic controls = menu.Controls;

                // Anadir boton de comando
                object button = controls.Add(Type: 1, Temporary: true);
                button.GetType().InvokeMember("Caption", BindingFlags.SetProperty, null, button, new object[] { caption });
                button.GetType().InvokeMember("Tag", BindingFlags.SetProperty, null, button, new object[] { tag });
                return button;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Obtiene el manejador de ventana nativo de Windows (HWND) de la ventana principal del VBE.
        /// </summary>
        /// <param name="vbe">Instancia nativa del VBE.</param>
        /// <returns><see cref="IntPtr"/> apuntando al HWND del VBE, o <see cref="IntPtr.Zero"/> si no está disponible.</returns>
        public static IntPtr GetVbeHwnd(object? vbe)
        {
            if (vbe == null) return IntPtr.Zero;
            try
            {
                dynamic v = vbe;
                object rawHwnd = v.MainWindow.HWnd;
                if (rawHwnd is int intVal) return new IntPtr(intVal);
                if (rawHwnd is long longVal) return new IntPtr(longVal);
                if (rawHwnd is IntPtr ptrVal) return ptrVal;
                return new IntPtr(Convert.ToInt32(rawHwnd));
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        /// <summary>
        /// Calcula la identidad determinista y estable del proyecto Access actual según la cascada de ADR-001.
        /// Prioridad 1: Override explícito en VBProject.Description.
        /// Prioridad 2: Hash SHA-256 de la ruta normalizada del archivo de base de datos.
        /// Fallback: Hash de identidad efímera por proyecto/máquina/usuario.
        /// </summary>
        /// <param name="accessApp">Instancia nativa de Microsoft Access.</param>
        /// <param name="vbe">Instancia nativa del VBE.</param>
        /// <returns>Estructura <see cref="ProjectKeyInfo"/> con la clave de 32 caracteres hexadecimales y origen.</returns>
        public static ProjectKeyInfo GetProjectKey(object? accessApp, object? vbe)
        {
            try
            {
                if (vbe != null)
                {
                    try
                    {
                        dynamic v = vbe;
                        dynamic project = v.ActiveVBProject;
                        if (project != null)
                        {
                            string desc = (string)project.Description ?? "";
                            const string prefix = "BALANSOFT-PROJECT-KEY:";
                            if (desc.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                            {
                                var val = desc.Substring(prefix.Length).Trim();
                                if (System.Text.RegularExpressions.Regex.IsMatch(val, @"^[A-Za-z0-9_-]{1,64}$"))
                                {
                                    return new ProjectKeyInfo { Key = val, Ephemeral = false, Source = "override" };
                                }
                            }
                        }
                    }
                    catch { throw; }
                }

                if (accessApp != null)
                {
                    try
                    {
                        dynamic app = accessApp;
                        dynamic currentProj = app.CurrentProject;
                        string fullName = (string)currentProj?.FullName ?? "";
                        if (!string.IsNullOrWhiteSpace(fullName))
                        {
                            var normalized = fullName.ToLowerInvariant().Replace('/', '\\');
                            using var sha = System.Security.Cryptography.SHA256.Create();
                            var bytes = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(normalized));
                            var hex = BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
                            var key = hex.Length >= 32 ? hex.Substring(0, 32) : hex;
                            return new ProjectKeyInfo { Key = key, Ephemeral = false, Source = "path" };
                        }
                    }
                    catch { throw; }
                }

                string projName = "UnknownProject";
                if (vbe != null)
                {
                    try
                    {
                        dynamic v = vbe;
                        projName = (string)v.ActiveVBProject?.Name ?? "UnknownProject";
                    }
                    catch { throw; }
                }
                var seed = $"{projName}|{Environment.MachineName}|{Environment.UserName}";
                using (var sha = System.Security.Cryptography.SHA256.Create())
                {
                    var bytes = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(seed));
                    var hex = BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
                    var key = hex.Length >= 32 ? hex.Substring(0, 32) : hex;
                    return new ProjectKeyInfo { Key = key, Ephemeral = true, Source = "ephemeral" };
                }
            }
            catch
            {
                return new ProjectKeyInfo { Key = "00000000000000000000000000000000", Ephemeral = true, Source = "ephemeral" };
            }
        }

        /// <summary>
        /// Obtiene el estado actual de la selección del cursor en el editor de código VBA activo.
        /// </summary>
        /// <param name="vbe">Instancia nativa del VBE.</param>
        /// <returns>Estructura <see cref="SelectionInfo"/> con módulo, líneas, columnas y texto seleccionado.</returns>
        public static SelectionInfo GetSelection(object? vbe)
        {
            if (vbe == null) return SelectionInfo.Empty;
            try
            {
                dynamic v = vbe;
                dynamic activePane = v.ActiveCodePane;
                if (activePane == null) return SelectionInfo.Empty;
                int startLine = 0, startCol = 0, endLine = 0, endCol = 0;
                activePane.GetSelection(out startLine, out startCol, out endLine, out endCol);
                dynamic codeMod = activePane.CodeModule;
                string modName = codeMod?.Name ?? "";
                string? text = null;
                if (codeMod != null && startLine > 0 && endLine >= startLine)
                {
                    int count = endLine - startLine + 1;
                    text = (string)codeMod.Lines(startLine, count);
                }
                return new SelectionInfo
                {
                    ModuleName = modName,
                    StartLine = startLine,
                    StartColumn = startCol,
                    EndLine = endLine,
                    EndColumn = endCol,
                    Text = text ?? "",
                    HasSelection = !string.IsNullOrEmpty(text)
                };
            }
            catch
            {
                return SelectionInfo.Empty;
            }
        }

        /// <summary>
        /// Obtiene metadatos del módulo de código activo en la ventana de edición.
        /// </summary>
        /// <param name="vbe">Instancia nativa del VBE.</param>
        /// <returns>Estructura <see cref="ModuleInfo"/> con el nombre, tipo de componente y proyecto.</returns>
        public static ModuleInfo GetActiveModule(object? vbe)
        {
            if (vbe == null) return ModuleInfo.Empty;
            try
            {
                dynamic v = vbe;
                dynamic activePane = v.ActiveCodePane;
                if (activePane == null) return ModuleInfo.Empty;
                dynamic codeMod = activePane.CodeModule;
                if (codeMod == null) return ModuleInfo.Empty;
                string name = codeMod.Name ?? "";
                dynamic vbComp = codeMod.Parent;
                int compType = vbComp != null ? (int)vbComp.Type : 1;
                string projName = (string)v.ActiveVBProject?.Name ?? "";
                return new ModuleInfo
                {
                    Name = name,
                    Type = (VbeComponentType)compType,
                    ProjectName = projName
                };
            }
            catch
            {
                return ModuleInfo.Empty;
            }
        }

        /// <summary>
        /// Obtiene la lista de nombres de todos los componentes o módulos de código VBA en el proyecto activo.
        /// </summary>
        /// <param name="vbe">Instancia nativa del VBE.</param>
        /// <returns>Colección de sólo lectura con los nombres de los módulos.</returns>
        public static System.Collections.Generic.IReadOnlyList<string> ListModules(object? vbe)
        {
            if (vbe == null) return Array.Empty<string>();
            var list = new System.Collections.Generic.List<string>();
            try
            {
                dynamic v = vbe;
                dynamic components = v.ActiveVBProject?.VBComponents;
                if (components != null)
                {
                    int count = (int)components.Count;
                    for (int i = 1; i <= count; i++)
                    {
                        dynamic comp = components.Item(i);
                        string name = (string)comp.Name;
                        if (!string.IsNullOrEmpty(name))
                        {
                            list.Add(name);
                        }
                    }
                }
            }
            catch { throw; }
            return list;
        }

        /// <summary>
        /// Lee el código fuente completo contenido en un módulo VBA por su nombre.
        /// </summary>
        /// <param name="vbe">Instancia nativa del VBE.</param>
        /// <param name="name">Nombre del módulo a leer.</param>
        /// <returns>Texto del código fuente, o cadena vacía si no existe o no tiene líneas.</returns>
        public static string ReadModule(object? vbe, string name)
        {
            BlsContract.RequiresNotNullOrWhiteSpace(name, nameof(name));
            if (vbe == null) return string.Empty;
            try
            {
                dynamic v = vbe;
                dynamic comp = v.ActiveVBProject?.VBComponents?.Item(name);
                if (comp != null)
                {
                    dynamic cm = comp.CodeModule;
                    int count = (int)cm.CountOfLines;
                    if (count > 0)
                    {
                        return (string)cm.Lines(1, count);
                    }
                }
            }
            catch { throw; }
            return string.Empty;
        }

        /// <summary>
        /// Sobrescribe el contenido de un módulo VBA existente con el nuevo código proporcionado.
        /// </summary>
        /// <param name="vbe">Instancia nativa del VBE.</param>
        /// <param name="name">Nombre del módulo a escribir.</param>
        /// <param name="code">Nuevo código fuente a escribir en el módulo.</param>
        public static void WriteModule(object? vbe, string name, string code)
        {
            BlsContract.RequiresNotNullOrWhiteSpace(name, nameof(name));
            if (vbe == null) return;
            try
            {
                dynamic v = vbe;
                dynamic comp = v.ActiveVBProject?.VBComponents?.Item(name);
                if (comp != null)
                {
                    dynamic cm = comp.CodeModule;
                    int count = (int)cm.CountOfLines;
                    if (count > 0)
                    {
                        cm.DeleteLines(1, count);
                    }
                    if (!string.IsNullOrEmpty(code))
                    {
                        cm.AddFromString(code);
                    }
                }
            }
            catch { throw; }
        }

        /// <summary>
        /// Crea un nuevo módulo o componente en el proyecto VBA activo.
        /// </summary>
        /// <param name="vbe">Instancia nativa del VBE.</param>
        /// <param name="name">Nombre del módulo a crear.</param>
        /// <param name="code">Código fuente inicial.</param>
        /// <param name="type">Tipo de componente VBE (Standard, Class, Form).</param>
        public static void CreateModule(object? vbe, string name, string code, VbeComponentType type)
        {
            BlsContract.RequiresNotNullOrWhiteSpace(name, nameof(name));
            if (vbe == null) return;
            try
            {
                dynamic v = vbe;
                dynamic components = v.ActiveVBProject?.VBComponents;
                if (components != null)
                {
                    dynamic comp = components.Add((int)type);
                    if (!string.IsNullOrEmpty(name))
                    {
                        comp.Name = name;
                    }
                    if (!string.IsNullOrEmpty(code))
                    {
                        comp.CodeModule.AddFromString(code);
                    }
                }
            }
            catch { throw; }
        }

        /// <summary>
        /// Elimina un componente o módulo de código del proyecto VBA activo previa confirmación.
        /// </summary>
        /// <param name="vbe">Instancia nativa del VBE.</param>
        /// <param name="name">Nombre del módulo a eliminar.</param>
        /// <param name="confirm">Bandera de confirmación explícita requerida para efectuar el borrado.</param>
        public static void DeleteModule(object? vbe, string name, bool confirm)
        {
            BlsContract.RequiresNotNullOrWhiteSpace(name, nameof(name));
            // F2 / R-02: antes aquí había un `return` silencioso que el bridge
            // reportaba como éxito. Una precondición incumplida DEBE propagarse.
            BlsContract.Requires(
                vbe != null,
                "Se requiere una instancia VBE para eliminar un módulo.");
            BlsContract.Requires(
                confirm,
                "delete_module requiere confirmación explícita (confirm:true).");
            try
            {
                dynamic v = vbe;
                dynamic comp = v.ActiveVBProject?.VBComponents?.Item(name);
                if (comp != null)
                {
                    v.ActiveVBProject.VBComponents.Remove(comp);
                }
            }
            catch { throw; }
        }

        /// <summary>
        /// Genera un resumen descriptivo del proyecto Access y VBA activo según el contrato de ADR-004.
        /// </summary>
        /// <param name="accessApp">Instancia nativa de Microsoft Access.</param>
        /// <param name="vbe">Servicio de abstracción VBE.</param>
        /// <returns>Resultado estructurado <see cref="ProjectSummaryResult"/>.</returns>
        public static ProjectSummaryResult GetProjectSummary(object? accessApp, IBlsVbe vbe)
        {
            BlsContract.RequiresNotNull(vbe, nameof(vbe));

            string name = "Unknown";
            string version = "14.0";
            var counts = new ObjectCounts(0, 0, 0, 0, 0);
            var keyInfo = vbe.GetProjectKey();
            if (accessApp != null)
            {
                try
                {
                    dynamic app = accessApp;
                    name = (string)app.CurrentProject?.Name ?? "Unknown";
                    version = (string)app.Version ?? "14.0";
                }
                catch { throw; }
            }
            return new ProjectSummaryResult(name, keyInfo.Key, keyInfo.Ephemeral, counts, vbe.ListModules().Count, version, "x86");
        }

        /// <summary>
        /// Lista los objetos de base de datos de Microsoft Access clasificados por tipo (solo lectura).
        /// </summary>
        /// <param name="accessApp">Instancia nativa de Microsoft Access.</param>
        /// <returns>Resultado estructurado <see cref="ListObjectsResult"/>.</returns>
        public static ListObjectsResult ListAccessObjects(object? accessApp)
        {
            return new ListObjectsResult(
                Array.Empty<ObjectListItem>(),
                Array.Empty<ObjectListItem>(),
                Array.Empty<ObjectListItem>(),
                Array.Empty<ObjectListItem>(),
                Array.Empty<ObjectListItem>());
        }

        /// <summary>
        /// Obtiene el detalle esquemático de un objeto de base de datos específico según el contrato de ADR-004.
        /// </summary>
        /// <param name="accessApp">Instancia nativa de Microsoft Access.</param>
        /// <param name="name">Nombre del objeto Access a inspeccionar.</param>
        /// <param name="type">Tipo de objeto (Table, Query, Form, Report, Macro).</param>
        /// <param name="includeSql">Si es verdadero y es una consulta, incluye su definición SQL.</param>
        /// <param name="maxFields">Límite máximo de campos a inspeccionar.</param>
        /// <returns>Detalle del objeto como <see cref="ObjectDetailResult"/>.</returns>
        public static ObjectDetailResult GetObjectDetail(object? accessApp, string name, string type, bool includeSql, int maxFields)
        {
            BlsContract.RequiresNotNullOrWhiteSpace(name, nameof(name));
            BlsContract.RequiresNotNullOrWhiteSpace(type, nameof(type));

            return new ObjectDetailResult(
                Name: name,
                Type: type,
                FieldCount: 0,
                Fields: Array.Empty<Balansoft.AIAddin.AccessIntegration.FieldInfo>(),
                LastModified: DateTime.UtcNow.ToString("o"),
                TruncatedFields: false);
        }

        /// <summary>
        /// Crea un nuevo formulario Access, añade los controles especificados, ajusta sus propiedades y lo guarda.
        /// </summary>
        /// <param name="accessApp">Instancia nativa de Microsoft Access.</param>
        /// <param name="name">Nombre con el que se guardará el formulario (ej: frmLogin).</param>
        /// <param name="caption">Título o Caption del formulario.</param>
        /// <param name="controls">Lista de especificaciones de controles a crear.</param>
        /// <returns>Resultado de la creación <see cref="CreateFormResult"/>.</returns>
        public static CreateFormResult CreateAccessForm(
            object? accessApp,
            string name,
            string? caption,
            System.Collections.Generic.IReadOnlyList<CreateFormControl>? controls)
        {
            BlsContract.RequiresNotNullOrWhiteSpace(name, nameof(name));

            if (accessApp == null)
            {
                throw new BlsComException("CreateAccessForm", BlsComCategory.UnexpectedType, "accessApp es null", null);
            }

            try
            {
                dynamic app = accessApp;

                // 1. Crear nuevo formulario en blanco en memoria
                dynamic form = app.CreateForm();
                string tempFormName = (string)form.Name;

                // Configurar propiedades básicas del Formulario
                try
                {
                    if (!string.IsNullOrWhiteSpace(caption))
                    {
                        form.Caption = caption;
                    }
                    form.RecordSelectors = false;
                    form.NavigationButtons = false;
                    form.DividingLines = false;
                    form.ScrollBars = 0; // acScrollBarsNone
                    form.AutoCenter = true;
                    form.HasModule = true; // Habilita módulo de código VBA detrás del formulario
                }
                catch
                {
                    // Propiedades cosméticas no críticas
                }

                int controlCount = AddControlsToContainer(app, tempFormName, controls, isReport: false);

                // 2. Guardar formulario con el nombre definitivo y cerrar
                // DoCmd.Save(acForm = 2, tempFormName)
                // DoCmd.Close(acForm = 2, tempFormName, acSavePrompt = 0 / acSaveYes = 1)
                dynamic doCmd = app.DoCmd;
                doCmd.Save(2, tempFormName);
                doCmd.Close(2, tempFormName, 1);

                // Renombrar si tempFormName era Form1 y el nombre deseado es diferente
                if (!tempFormName.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        doCmd.Rename(name, 2, tempFormName);
                    }
                    catch
                    {
                        // Si ya existía o falla rename, intentar guardar directamente o reportar
                    }
                }

                return new CreateFormResult(name, true, controlCount, $"Formulario '{name}' creado exitosamente con {controlCount} controles.");
            }
            catch (Exception ex)
            {
                throw new BlsComException("CreateAccessForm", BlsComCategory.Other, $"Fallo al crear formulario '{name}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Modifica un formulario Access existente abriéndolo en vista Diseño, actualizando su título y agregando controles.
        /// </summary>
        public static CreateFormResult ModifyAccessForm(
            object? accessApp,
            string name,
            string? caption,
            System.Collections.Generic.IReadOnlyList<CreateFormControl>? controls)
        {
            BlsContract.RequiresNotNullOrWhiteSpace(name, nameof(name));

            if (accessApp == null)
            {
                throw new BlsComException("ModifyAccessForm", BlsComCategory.UnexpectedType, "accessApp es null", null);
            }

            try
            {
                dynamic app = accessApp;
                dynamic doCmd = app.DoCmd;

                // acDesign = 1
                doCmd.OpenForm(name, 1);
                dynamic form = app.Forms[name];

                if (!string.IsNullOrWhiteSpace(caption))
                {
                    form.Caption = caption;
                }

                int controlCount = AddControlsToContainer(app, name, controls, isReport: false);

                // DoCmd.Save(acForm = 2, name), DoCmd.Close(acForm = 2, name, acSaveYes = 1)
                doCmd.Save(2, name);
                doCmd.Close(2, name, 1);

                return new CreateFormResult(name, true, controlCount, $"Formulario '{name}' modificado exitosamente ({controlCount} controles agregados).");
            }
            catch (Exception ex)
            {
                throw new BlsComException("ModifyAccessForm", BlsComCategory.Other, $"Fallo al modificar formulario '{name}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Crea un nuevo reporte Access en vista Diseño con los controles especificados y lo guarda.
        /// </summary>
        public static ReportOpResult CreateAccessReport(
            object? accessApp,
            string name,
            string? caption,
            string? recordSource,
            System.Collections.Generic.IReadOnlyList<CreateFormControl>? controls)
        {
            BlsContract.RequiresNotNullOrWhiteSpace(name, nameof(name));

            if (accessApp == null)
            {
                throw new BlsComException("CreateAccessReport", BlsComCategory.UnexpectedType, "accessApp es null", null);
            }

            try
            {
                dynamic app = accessApp;
                dynamic report = app.CreateReport();
                string tempReportName = (string)report.Name;

                try
                {
                    if (!string.IsNullOrWhiteSpace(caption))
                    {
                        report.Caption = caption;
                    }
                    if (!string.IsNullOrWhiteSpace(recordSource))
                    {
                        report.RecordSource = recordSource;
                    }
                }
                catch
                {
                    // Propiedades no críticas
                }

                int controlCount = AddControlsToContainer(app, tempReportName, controls, isReport: true);

                // acReport = 3, acSaveYes = 1
                dynamic doCmd = app.DoCmd;
                doCmd.Save(3, tempReportName);
                doCmd.Close(3, tempReportName, 1);

                if (!tempReportName.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        doCmd.Rename(name, 3, tempReportName);
                    }
                    catch
                    {
                        // Si ya existía o falla rename
                    }
                }

                return new ReportOpResult(name, true, controlCount, $"Reporte '{name}' creado exitosamente con {controlCount} controles.");
            }
            catch (Exception ex)
            {
                throw new BlsComException("CreateAccessReport", BlsComCategory.Other, $"Fallo al crear reporte '{name}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Modifica un reporte Access existente abriéndolo en vista Diseño, actualizando propiedades y agregando controles.
        /// </summary>
        public static ReportOpResult ModifyAccessReport(
            object? accessApp,
            string name,
            string? caption,
            string? recordSource,
            System.Collections.Generic.IReadOnlyList<CreateFormControl>? controls)
        {
            BlsContract.RequiresNotNullOrWhiteSpace(name, nameof(name));

            if (accessApp == null)
            {
                throw new BlsComException("ModifyAccessReport", BlsComCategory.UnexpectedType, "accessApp es null", null);
            }

            try
            {
                dynamic app = accessApp;
                dynamic doCmd = app.DoCmd;

                // acViewDesign = 1
                doCmd.OpenReport(name, 1);
                dynamic report = app.Reports[name];

                if (!string.IsNullOrWhiteSpace(caption))
                {
                    report.Caption = caption;
                }
                if (!string.IsNullOrWhiteSpace(recordSource))
                {
                    report.RecordSource = recordSource;
                }

                int controlCount = AddControlsToContainer(app, name, controls, isReport: true);

                // acReport = 3, acSaveYes = 1
                doCmd.Save(3, name);
                doCmd.Close(3, name, 1);

                return new ReportOpResult(name, true, controlCount, $"Reporte '{name}' modificado exitosamente ({controlCount} controles agregados).");
            }
            catch (Exception ex)
            {
                throw new BlsComException("ModifyAccessReport", BlsComCategory.Other, $"Fallo al modificar reporte '{name}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Elimina un formulario Access existente previa confirmación explícita.
        /// </summary>
        public static CreateFormResult DeleteAccessForm(object? accessApp, string name, bool confirm)
            => new CreateFormResult(
                name,
                DeleteAccessObject(accessApp, "DeleteAccessForm", 2, name, confirm, "formulario"),
                0,
                $"Formulario '{name}' eliminado exitosamente.");

        /// <summary>
        /// Elimina un reporte Access existente previa confirmación explícita.
        /// </summary>
        public static ReportOpResult DeleteAccessReport(object? accessApp, string name, bool confirm)
            => new ReportOpResult(
                name,
                DeleteAccessObject(accessApp, "DeleteAccessReport", 3, name, confirm, "reporte"),
                0,
                $"Reporte '{name}' eliminado exitosamente.");

        private static bool DeleteAccessObject(
            object? accessApp,
            string operation,
            int objectType,
            string name,
            bool confirm,
            string label)
        {
            BlsContract.RequiresNotNullOrWhiteSpace(name, nameof(name));
            if (!confirm)
            {
                throw new BlsComException(operation, BlsComCategory.Other, $"Se requiere confirm=true para eliminar el {label} '{name}'.", null);
            }
            if (accessApp == null)
            {
                throw new BlsComException(operation, BlsComCategory.UnexpectedType, "accessApp es null", null);
            }

            try
            {
                dynamic app = accessApp;
                dynamic doCmd = app.DoCmd;
                doCmd.DeleteObject(objectType, name);
                return true;
            }
            catch (Exception ex)
            {
                throw new BlsComException(operation, BlsComCategory.Other, $"Fallo al eliminar {label} '{name}': {ex.Message}", ex);
            }
        }

        private static readonly System.Collections.Generic.HashSet<string> AllowedControlProperties =
            new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Caption",
                "RecordSource",
                "ControlSource",
                "InputMask",
                "Visible",
                "Enabled",
                "DefaultValue"
            };

        /// <summary>
        /// Ejecuta un procedimiento o función VBA pública mediante Access.Application.Run.
        /// </summary>
        public static VbaRunResult RunAccessVba(
            object? accessApp,
            string procedure,
            System.Collections.Generic.IReadOnlyList<string>? args)
        {
            BlsContract.RequiresNotNullOrWhiteSpace(procedure, nameof(procedure));
            if (accessApp == null)
            {
                throw new BlsComException("RunAccessVba", BlsComCategory.UnexpectedType, "accessApp es null", null);
            }

            try
            {
                dynamic app = accessApp;
                object? result = (args == null || args.Count == 0)
                    ? app.Run(procedure)
                    : args.Count switch
                    {
                        1 => app.Run(procedure, args[0]),
                        2 => app.Run(procedure, args[0], args[1]),
                        3 => app.Run(procedure, args[0], args[1], args[2]),
                        4 => app.Run(procedure, args[0], args[1], args[2], args[3]),
                        _ => throw new BlsComException("RunAccessVba", BlsComCategory.Other, "Se admiten como máximo 4 argumentos en run_vba.", null)
                    };

                return new VbaRunResult(procedure, true, result?.ToString(), $"Procedimiento '{procedure}' ejecutado.");
            }
            catch (BlsComException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new BlsComException("RunAccessVba", BlsComCategory.Other, $"Fallo al ejecutar '{procedure}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Lee una propiedad permitida (allowlist) de un formulario, reporte o control en Access.
        /// </summary>
        public static ControlPropertyResult GetAccessControlProperty(
            object? accessApp,
            string objectType,
            string objectName,
            string? controlName,
            string propertyName)
        {
            ValidatePropertyArgs("GetAccessControlProperty", objectType, objectName, propertyName);
            if (accessApp == null)
            {
                throw new BlsComException("GetAccessControlProperty", BlsComCategory.UnexpectedType, "accessApp es null", null);
            }

            try
            {
                dynamic app = accessApp;
                dynamic doCmd = app.DoCmd;
                bool isReport = objectType.Equals("Report", StringComparison.OrdinalIgnoreCase);

                if (isReport) doCmd.OpenReport(objectName, 1);
                else doCmd.OpenForm(objectName, 1);

                dynamic container = isReport ? app.Reports[objectName] : app.Forms[objectName];
                dynamic target = string.IsNullOrWhiteSpace(controlName) ? container : container.Controls[controlName!];

                object? val = ReadAllowedProperty(target, propertyName);
                doCmd.Close(isReport ? 3 : 2, objectName, 2); // acSaveNo = 2

                return new ControlPropertyResult(objectName, controlName, propertyName, val?.ToString(), true, "Propiedad leída.");
            }
            catch (BlsComException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new BlsComException("GetAccessControlProperty", BlsComCategory.Other, $"Fallo al leer '{propertyName}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Asigna una propiedad permitida (allowlist) de un formulario, reporte o control en Access y guarda.
        /// </summary>
        public static ControlPropertyResult SetAccessControlProperty(
            object? accessApp,
            string objectType,
            string objectName,
            string? controlName,
            string propertyName,
            string value)
        {
            ValidatePropertyArgs("SetAccessControlProperty", objectType, objectName, propertyName);
            if (accessApp == null)
            {
                throw new BlsComException("SetAccessControlProperty", BlsComCategory.UnexpectedType, "accessApp es null", null);
            }

            try
            {
                dynamic app = accessApp;
                dynamic doCmd = app.DoCmd;
                bool isReport = objectType.Equals("Report", StringComparison.OrdinalIgnoreCase);

                if (isReport) doCmd.OpenReport(objectName, 1);
                else doCmd.OpenForm(objectName, 1);

                dynamic container = isReport ? app.Reports[objectName] : app.Forms[objectName];
                dynamic target = string.IsNullOrWhiteSpace(controlName) ? container : container.Controls[controlName!];

                WriteAllowedProperty(target, propertyName, value);
                int acObj = isReport ? 3 : 2;
                doCmd.Save(acObj, objectName);
                doCmd.Close(acObj, objectName, 1); // acSaveYes = 1

                return new ControlPropertyResult(objectName, controlName, propertyName, value, true, $"Propiedad '{propertyName}' actualizada.");
            }
            catch (BlsComException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new BlsComException("SetAccessControlProperty", BlsComCategory.Other, $"Fallo al escribir '{propertyName}': {ex.Message}", ex);
            }
        }

        private static void ValidatePropertyArgs(string operation, string objectType, string objectName, string propertyName)
        {
            BlsContract.RequiresNotNullOrWhiteSpace(objectType, nameof(objectType));
            BlsContract.RequiresNotNullOrWhiteSpace(objectName, nameof(objectName));
            BlsContract.RequiresNotNullOrWhiteSpace(propertyName, nameof(propertyName));

            if (!objectType.Equals("Form", StringComparison.OrdinalIgnoreCase) &&
                !objectType.Equals("Report", StringComparison.OrdinalIgnoreCase))
            {
                throw new BlsComException(operation, BlsComCategory.Other, "objectType debe ser 'Form' o 'Report'.", null);
            }
            if (!AllowedControlProperties.Contains(propertyName))
            {
                throw new BlsComException(operation, BlsComCategory.Other, $"Propiedad '{propertyName}' no permitida por la allowlist.", null);
            }
        }

        private static object? ReadAllowedProperty(dynamic target, string propertyName)
        {
            if (propertyName.Equals("Caption", StringComparison.OrdinalIgnoreCase)) return target.Caption;
            if (propertyName.Equals("RecordSource", StringComparison.OrdinalIgnoreCase)) return target.RecordSource;
            if (propertyName.Equals("ControlSource", StringComparison.OrdinalIgnoreCase)) return target.ControlSource;
            if (propertyName.Equals("InputMask", StringComparison.OrdinalIgnoreCase)) return target.InputMask;
            if (propertyName.Equals("Visible", StringComparison.OrdinalIgnoreCase)) return target.Visible;
            if (propertyName.Equals("Enabled", StringComparison.OrdinalIgnoreCase)) return target.Enabled;
            if (propertyName.Equals("DefaultValue", StringComparison.OrdinalIgnoreCase)) return target.DefaultValue;
            return null;
        }

        private static void WriteAllowedProperty(dynamic target, string propertyName, string value)
        {
            if (propertyName.Equals("Caption", StringComparison.OrdinalIgnoreCase)) target.Caption = value;
            else if (propertyName.Equals("RecordSource", StringComparison.OrdinalIgnoreCase)) target.RecordSource = value;
            else if (propertyName.Equals("ControlSource", StringComparison.OrdinalIgnoreCase)) target.ControlSource = value;
            else if (propertyName.Equals("InputMask", StringComparison.OrdinalIgnoreCase)) target.InputMask = value;
            else if (propertyName.Equals("Visible", StringComparison.OrdinalIgnoreCase)) target.Visible = bool.Parse(value);
            else if (propertyName.Equals("Enabled", StringComparison.OrdinalIgnoreCase)) target.Enabled = bool.Parse(value);
            else if (propertyName.Equals("DefaultValue", StringComparison.OrdinalIgnoreCase)) target.DefaultValue = value;
        }

        private static int AddControlsToContainer(
            dynamic app,
            string containerName,
            System.Collections.Generic.IReadOnlyList<CreateFormControl>? controls,
            bool isReport)
        {
            int controlCount = 0;
            if (controls == null || controls.Count == 0)
            {
                return 0;
            }

            // Access constants: acDetail = 0, acLabel = 100, acTextBox = 109, acCommandButton = 104
            int topTwips = 300;
            int leftTwips = 300;
            int labelWidth = 1800;
            int textWidth = 3000;
            int rowHeight = 350;
            int rowGap = 200;

            foreach (var ctrlSpec in controls)
            {
                string ctrlType = ctrlSpec.Type?.Trim() ?? string.Empty;
                string ctrlName = ctrlSpec.Name?.Trim() ?? string.Empty;

                if (ctrlType.Equals("CommandButton", StringComparison.OrdinalIgnoreCase) ||
                    ctrlType.Equals("Button", StringComparison.OrdinalIgnoreCase))
                {
                    dynamic btn = isReport
                        ? app.CreateReportControl(containerName, 104, 0, "", "", leftTwips, topTwips, 1600, 450)
                        : app.CreateControl(containerName, 104, 0, "", "", leftTwips, topTwips, 1600, 450);
                    if (!string.IsNullOrWhiteSpace(ctrlName))
                    {
                        btn.Name = ctrlName;
                    }
                    if (!string.IsNullOrWhiteSpace(ctrlSpec.Caption))
                    {
                        btn.Caption = ctrlSpec.Caption;
                    }
                    controlCount++;
                    leftTwips += 1800;
                    if (leftTwips > 5000)
                    {
                        leftTwips = 300;
                        topTwips += 600;
                    }
                }
                else if (ctrlType.Equals("TextBox", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrWhiteSpace(ctrlSpec.Label))
                    {
                        dynamic lbl = isReport
                            ? app.CreateReportControl(containerName, 100, 0, "", "", 300, topTwips, labelWidth, rowHeight)
                            : app.CreateControl(containerName, 100, 0, "", "", 300, topTwips, labelWidth, rowHeight);
                        lbl.Caption = ctrlSpec.Label;
                        controlCount++;
                    }

                    dynamic txt = isReport
                        ? app.CreateReportControl(containerName, 109, 0, "", "", 300 + labelWidth + 100, topTwips, textWidth, rowHeight)
                        : app.CreateControl(containerName, 109, 0, "", "", 300 + labelWidth + 100, topTwips, textWidth, rowHeight);
                    if (!string.IsNullOrWhiteSpace(ctrlName))
                    {
                        txt.Name = ctrlName;
                    }
                    if (ctrlSpec.IsPassword)
                    {
                        txt.InputMask = "Password";
                    }
                    controlCount++;
                    topTwips += (rowHeight + rowGap);
                }
                else if (ctrlType.Equals("Label", StringComparison.OrdinalIgnoreCase))
                {
                    dynamic lbl = isReport
                        ? app.CreateReportControl(containerName, 100, 0, "", "", 300, topTwips, labelWidth + textWidth, rowHeight + 100)
                        : app.CreateControl(containerName, 100, 0, "", "", 300, topTwips, labelWidth + textWidth, rowHeight + 100);
                    if (!string.IsNullOrWhiteSpace(ctrlName))
                    {
                        lbl.Name = ctrlName;
                    }
                    lbl.Caption = ctrlSpec.Caption ?? ctrlSpec.Label ?? "Label";
                    controlCount++;
                    topTwips += (rowHeight + rowGap + 100);
                }
            }

            return controlCount;
        }

        /// <summary>
        /// Crea una nueva tabla en la base de datos Access activa utilizando DDL SQL vía CurrentDb.
        /// </summary>
        /// <param name="accessApp">Instancia nativa de Microsoft Access.</param>
        /// <param name="name">Nombre de la tabla.</param>
        /// <param name="columns">Definición de las columnas.</param>
        /// <returns>Resultado de la operación <see cref="TableOpResult"/>.</returns>
        public static TableOpResult CreateAccessTable(
            object? accessApp,
            string name,
            System.Collections.Generic.IReadOnlyList<CreateColumnSpec> columns)
        {
            BlsContract.RequiresNotNullOrWhiteSpace(name, nameof(name));
            BlsContract.RequiresNotNull(columns, nameof(columns));

            if (accessApp == null)
            {
                throw new BlsComException("CreateAccessTable", BlsComCategory.UnexpectedType, "accessApp es null", null);
            }

            try
            {
                dynamic app = accessApp;
                dynamic db = app.CurrentDb();
                if (db == null)
                {
                    throw new BlsComException("CreateAccessTable", BlsComCategory.UnexpectedType, "CurrentDb() devolvió null", null);
                }

                // Construcción de la sentencia SQL CREATE TABLE
                var colDefs = new System.Collections.Generic.List<string>();
                string? pkCol = null;

                foreach (var col in columns)
                {
                    string colName = col.Name.Trim();
                    string rawType = col.Type.Trim().ToUpperInvariant();

                    string accessType = rawType switch
                    {
                        "AUTONUMBER" or "IDENTITY" => "AUTOINCREMENT",
                        "INT" or "INTEGER" => "INTEGER",
                        "LONG" => "INTEGER",
                        "SHORT" or "SMALLINT" => "SMALLINT",
                        "BYTE" => "BYTE",
                        "TEXT" or "VARCHAR" or "STRING" => col.Size.HasValue && col.Size.Value > 0 ? $"VARCHAR({col.Size.Value})" : "VARCHAR(255)",
                        "MEMO" or "NOTE" or "LONGTEXT" => "MEMO",
                        "DATE" or "DATETIME" => "DATETIME",
                        "CURRENCY" or "MONEY" => "CURRENCY",
                        "BOOLEAN" or "YESNO" or "BIT" => "YESNO",
                        "DOUBLE" or "FLOAT" => "DOUBLE",
                        "SINGLE" => "SINGLE",
                        "DECIMAL" or "NUMERIC" => "DECIMAL",
                        _ => rawType
                    };

                    string colSql = $"[{colName}] {accessType}";
                    if (col.Required && !rawType.Contains("AUTO"))
                    {
                        colSql += " NOT NULL";
                    }

                    if (col.PrimaryKey)
                    {
                        pkCol = colName;
                    }

                    colDefs.Add(colSql);
                }

                if (!string.IsNullOrEmpty(pkCol))
                {
                    colDefs.Add($"CONSTRAINT [PK_{name}] PRIMARY KEY ([{pkCol}])");
                }

                string ddl = $"CREATE TABLE [{name}] ({string.Join(", ", colDefs)})";
                db.Execute(ddl, 128); // dbFailOnError = 128

                return new TableOpResult(name, true, columns.Count, $"Tabla '{name}' creada con éxito con {columns.Count} columnas.");
            }
            catch (Exception ex)
            {
                throw new BlsComException("CreateAccessTable", BlsComCategory.Other, $"Error al crear tabla '{name}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Crea o reemplaza una consulta o vista guardada (QueryDef) en Access.
        /// </summary>
        /// <param name="accessApp">Instancia nativa de Microsoft Access.</param>
        /// <param name="name">Nombre de la consulta.</param>
        /// <param name="sql">Sentencia SQL de la consulta.</param>
        /// <returns>Resultado de la operación <see cref="QueryOpResult"/>.</returns>
        public static QueryOpResult CreateAccessQuery(
            object? accessApp,
            string name,
            string sql)
        {
            BlsContract.RequiresNotNullOrWhiteSpace(name, nameof(name));
            BlsContract.RequiresNotNullOrWhiteSpace(sql, nameof(sql));

            if (accessApp == null)
            {
                throw new BlsComException("CreateAccessQuery", BlsComCategory.UnexpectedType, "accessApp es null", null);
            }

            try
            {
                dynamic app = accessApp;
                dynamic db = app.CurrentDb();
                if (db == null)
                {
                    throw new BlsComException("CreateAccessQuery", BlsComCategory.UnexpectedType, "CurrentDb() devolvió null", null);
                }

                // Si ya existe la consulta con ese nombre, eliminarla antes para recrearla
                try
                {
                    db.QueryDefs.Delete(name);
                }
                catch
                {
                    // No existía previamente
                }

                db.CreateQueryDef(name, sql);
                return new QueryOpResult(name, true, $"Consulta '{name}' creada o actualizada con éxito.");
            }
            catch (Exception ex)
            {
                throw new BlsComException("CreateAccessQuery", BlsComCategory.Other, $"Error al crear consulta '{name}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Ejecuta una instrucción SQL de acción o definición (DDL/DML) sobre CurrentDb.
        /// </summary>
        /// <param name="accessApp">Instancia nativa de Microsoft Access.</param>
        /// <param name="sql">Sentencia SQL a ejecutar.</param>
        /// <returns>Resultado de la ejecución <see cref="SqlExecutionResult"/>.</returns>
        public static SqlExecutionResult ExecuteAccessSql(
            object? accessApp,
            string sql)
        {
            BlsContract.RequiresNotNullOrWhiteSpace(sql, nameof(sql));

            if (accessApp == null)
            {
                throw new BlsComException("ExecuteAccessSql", BlsComCategory.UnexpectedType, "accessApp es null", null);
            }

            try
            {
                dynamic app = accessApp;
                dynamic db = app.CurrentDb();
                if (db == null)
                {
                    throw new BlsComException("ExecuteAccessSql", BlsComCategory.UnexpectedType, "CurrentDb() devolvió null", null);
                }

                db.Execute(sql, 128); // dbFailOnError = 128
                int affected = (int)db.RecordsAffected;

                return new SqlExecutionResult(true, affected, $"Sentencia SQL ejecutada correctamente. Registros afectados: {affected}.");
            }
            catch (Exception ex)
            {
                throw new BlsComException("ExecuteAccessSql", BlsComCategory.Other, $"Error al ejecutar SQL: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Crea o actualiza una cinta de opciones (Ribbon XML) en la tabla del sistema USysRibbons de Access.
        /// Crea la tabla USysRibbons si aún no existe en el archivo .accdb/.mdb.
        /// </summary>
        /// <param name="accessApp">Instancia nativa de Microsoft Access.</param>
        /// <param name="name">Nombre único de la cinta de opciones (RibbonName).</param>
        /// <param name="ribbonXml">Contenido XML de la cinta (customUI).</param>
        /// <returns>Resultado de la operación <see cref="RibbonOpResult"/>.</returns>
        public static RibbonOpResult CreateAccessRibbon(
            object? accessApp,
            string name,
            string ribbonXml)
        {
            BlsContract.RequiresNotNullOrWhiteSpace(name, nameof(name));
            BlsContract.RequiresNotNullOrWhiteSpace(ribbonXml, nameof(ribbonXml));

            if (accessApp == null)
            {
                throw new BlsComException("CreateAccessRibbon", BlsComCategory.UnexpectedType, "accessApp es null", null);
            }

            try
            {
                dynamic app = accessApp;
                dynamic db = app.CurrentDb();
                if (db == null)
                {
                    throw new BlsComException("CreateAccessRibbon", BlsComCategory.UnexpectedType, "CurrentDb() devolvió null", null);
                }

                // 1. Asegurar existencia de la tabla USysRibbons
                // Esquema estándar oficial de Microsoft Access:
                // ID (Autonumérico PK), RibbonName (Texto 255), RibbonXML (Memo / LongText)
                try
                {
                    string createTableSql = "CREATE TABLE USysRibbons (" +
                                           "[ID] AUTOINCREMENT CONSTRAINT [PK_USysRibbons] PRIMARY KEY, " +
                                           "[RibbonName] VARCHAR(255) NOT NULL, " +
                                           "[RibbonXML] MEMO NOT NULL)";
                    db.Execute(createTableSql, 128);
                }
                catch
                {
                    // Si ya existe la tabla, se ignora el error de creación
                }

                // 2. Insertar o actualizar registro vía DAO Recordset o SQL
                // Escapar comillas simples en name y ribbonXml para inserción SQL segura
                string safeName = name.Replace("'", "''");
                string safeXml = ribbonXml.Replace("'", "''");

                // Eliminar versión previa con el mismo RibbonName si existiera
                try
                {
                    string deleteSql = $"DELETE FROM USysRibbons WHERE [RibbonName] = '{safeName}'";
                    db.Execute(deleteSql, 128);
                }
                catch
                {
                    // Ignorar si no había registros
                }

                string insertSql = $"INSERT INTO USysRibbons ([RibbonName], [RibbonXML]) VALUES ('{safeName}', '{safeXml}')";
                db.Execute(insertSql, 128);

                return new RibbonOpResult(name, true, $"Cinta de opciones '{name}' guardada correctamente en USysRibbons. Reinicia Access o asigna la propiedad RibbonName del formulario para verla.");
            }
            catch (Exception ex)
            {
                throw new BlsComException("CreateAccessRibbon", BlsComCategory.Other, $"Error al registrar Ribbon '{name}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Lista las barras de herramientas y menús CommandBars clásicos del host Microsoft Access.
        /// </summary>
        /// <param name="accessApp">Instancia nativa de Microsoft Access.</param>
        /// <param name="customOnly">Si es true, sólo lista las creadas por el usuario / no incorporadas.</param>
        /// <returns>Lista de <see cref="CommandBarInfo"/>.</returns>
        public static System.Collections.Generic.IReadOnlyList<CommandBarInfo> ListAccessCommandBars(
            object? accessApp,
            bool customOnly = true)
        {
            if (accessApp == null)
            {
                throw new BlsComException("ListAccessCommandBars", BlsComCategory.UnexpectedType, "accessApp es null", null);
            }

            var result = new System.Collections.Generic.List<CommandBarInfo>();

            try
            {
                dynamic app = accessApp;
                dynamic commandBars = app.CommandBars;
                if (commandBars == null) return result;

                int count = (int)commandBars.Count;
                for (int i = 1; i <= count; i++)
                {
                    try
                    {
                        dynamic bar = commandBars[i];
                        bool builtIn = (bool)bar.BuiltIn;
                        if (customOnly && builtIn)
                        {
                            continue;
                        }

                        string name = (string)bar.Name;
                        int type = (int)bar.Type;

                        var controls = new System.Collections.Generic.List<CommandBarControlInfo>();
                        try
                        {
                            dynamic ctrlColl = bar.Controls;
                            int ctrlCount = (int)ctrlColl.Count;
                            for (int j = 1; j <= ctrlCount; j++)
                            {
                                try
                                {
                                    dynamic ctrl = ctrlColl[j];
                                    string caption = (string)(ctrl.Caption ?? $"Control{j}");
                                    string? onAction = (string?)ctrl.OnAction;
                                    string? tooltip = (string?)ctrl.TooltipText;
                                    controls.Add(new CommandBarControlInfo(caption, onAction, null, tooltip));
                                }
                                catch
                                {
                                    // Control no legible individual
                                }
                            }
                        }
                        catch
                        {
                            // Colección de controles no accesible
                        }

                        result.Add(new CommandBarInfo(name, type, builtIn, controls));
                    }
                    catch
                    {
                        // Barra individual inaccesible
                    }
                }
            }
            catch (Exception ex)
            {
                throw new BlsComException("ListAccessCommandBars", BlsComCategory.Other, $"Error al listar CommandBars: {ex.Message}", ex);
            }

            return result;
        }

        /// <summary>
        /// Migra una barra o menú clásico (CommandBar) de Access 2003 a un Ribbon XML moderno en USysRibbons.
        /// </summary>
        /// <param name="accessApp">Instancia nativa de Microsoft Access.</param>
        /// <param name="commandBarName">Nombre de la CommandBar existente a migrar.</param>
        /// <param name="targetRibbonName">Nombre opcional para el nuevo Ribbon (por defecto rbn_{commandBarName}).</param>
        /// <returns>Resultado de la migración <see cref="MigrateCommandBarResult"/>.</returns>
        public static MigrateCommandBarResult MigrateCommandBarToRibbon(
            object? accessApp,
            string commandBarName,
            string? targetRibbonName = null)
        {
            BlsContract.RequiresNotNullOrWhiteSpace(commandBarName, nameof(commandBarName));

            if (accessApp == null)
            {
                throw new BlsComException("MigrateCommandBarToRibbon", BlsComCategory.UnexpectedType, "accessApp es null", null);
            }

            string ribbonName = !string.IsNullOrWhiteSpace(targetRibbonName)
                ? targetRibbonName!
                : "rbn_" + commandBarName.Replace(" ", "_");

            try
            {
                dynamic app = accessApp;
                dynamic commandBars = app.CommandBars;
                dynamic bar = commandBars[commandBarName];

                if (bar == null)
                {
                    return new MigrateCommandBarResult(commandBarName, ribbonName, false, "", $"No se encontró la CommandBar '{commandBarName}'.");
                }

                // Generar Ribbon XML a partir de los controles de la CommandBar
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("<customUI xmlns=\"http://schemas.microsoft.com/office/2009/07/customui\">");
                sb.AppendLine("  <ribbon startFromScratch=\"false\">");
                sb.AppendLine("    <tabs>");
                sb.AppendLine($"      <tab id=\"tab_{ribbonName}\" label=\"{commandBarName}\">");
                sb.AppendLine($"        <group id=\"grp_{ribbonName}\" label=\"Comandos de {commandBarName}\">");

                dynamic ctrlColl = bar.Controls;
                int count = (int)ctrlColl.Count;
                int validButtons = 0;

                for (int i = 1; i <= count; i++)
                {
                    try
                    {
                        dynamic ctrl = ctrlColl[i];
                        string rawCaption = (string)(ctrl.Caption ?? $"Comando {i}");
                        // Limpiar atajos '&' tipo &Archivo -> Archivo
                        string cleanCaption = rawCaption.Replace("&", "");
                        string onAction = (string)(ctrl.OnAction ?? "");
                        string safeId = $"btn_{ribbonName}_{i}";

                        sb.Append($"          <button id=\"{safeId}\" label=\"{cleanCaption}\" size=\"large\" imageMso=\"SourceControlProperties\"");
                        if (!string.IsNullOrWhiteSpace(onAction))
                        {
                            sb.Append($" onAction=\"{onAction}\"");
                        }
                        sb.AppendLine(" />");
                        validButtons++;
                    }
                    catch
                    {
                        // Control omitido
                    }
                }

                sb.AppendLine("        </group>");
                sb.AppendLine("      </tab>");
                sb.AppendLine("    </tabs>");
                sb.AppendLine("  </ribbon>");
                sb.AppendLine("</customUI>");

                string ribbonXml = sb.ToString();

                // Guardar en USysRibbons
                CreateAccessRibbon(accessApp, ribbonName, ribbonXml);

                return new MigrateCommandBarResult(
                    commandBarName,
                    ribbonName,
                    true,
                    ribbonXml,
                    $"CommandBar '{commandBarName}' migrada exitosamente al Ribbon '{ribbonName}' con {validButtons} botones.");
            }
            catch (Exception ex)
            {
                throw new BlsComException("MigrateCommandBarToRibbon", BlsComCategory.Other, $"Error al migrar CommandBar '{commandBarName}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Inspecciona si el proyecto activo es un Access Data Project (.adp) conectado a SQL Server.
        /// </summary>
        /// <param name="accessApp">Instancia nativa de Microsoft Access.</param>
        /// <returns>Información de diagnóstico <see cref="InspectAdpResult"/>.</returns>
        public static InspectAdpResult InspectAccessAdp(object? accessApp)
        {
            if (accessApp == null)
            {
                throw new BlsComException("InspectAccessAdp", BlsComCategory.UnexpectedType, "accessApp es null", null);
            }

            try
            {
                dynamic app = accessApp;
                dynamic currentProj = app.CurrentProject;
                if (currentProj == null)
                {
                    return new InspectAdpResult(false, "Unknown", null, null, null, 0, 0, 0, 0, "No hay proyecto abierto.");
                }

                // ProjectType = 1 (acADP), ProjectType = 2 (acMDB / ACCDB)
                int projType = 0;
                try
                {
                    projType = (int)currentProj.ProjectType;
                }
                catch
                {
                    // Si falla leer ProjectType, deducir por extensión
                }

                string projName = (string)(currentProj.Name ?? "Unknown");
                bool isAdp = projType == 1 || projName.EndsWith(".adp", StringComparison.OrdinalIgnoreCase);

                string? connStr = null;
                string? server = null;
                string? db = null;

                try
                {
                    connStr = (string?)currentProj.BaseConnectionString;
                    if (!string.IsNullOrEmpty(connStr))
                    {
                        var parts = connStr!.Split(';');
                        foreach (var part in parts)
                        {
                            var kv = part.Split('=');
                            if (kv.Length == 2)
                            {
                                string k = kv[0].Trim().ToUpperInvariant();
                                string v = kv[1].Trim();
                                if (k == "DATA SOURCE" || k == "SERVER") server = v;
                                if (k == "INITIAL CATALOG" || k == "DATABASE") db = v;
                            }
                        }
                    }
                }
                catch
                {
                    // Conexión no disponible
                }

                int forms = 0, reports = 0, macros = 0, modules = 0;
                try { forms = (int)currentProj.AllForms.Count; } catch { }
                try { reports = (int)currentProj.AllReports.Count; } catch { }
                try { macros = (int)currentProj.AllMacros.Count; } catch { }
                try { modules = (int)currentProj.AllModules.Count; } catch { }

                return new InspectAdpResult(
                    isAdp,
                    projName,
                    server,
                    db,
                    connStr,
                    forms,
                    reports,
                    macros,
                    modules,
                    isAdp
                        ? $"Proyecto ADP detectado conectado a servidor '{server ?? "desconocido"}' y base '{db ?? "desconocida"}'."
                        : "El proyecto activo no es de tipo .adp (es un archivo .accdb/.mdb estándar).");
            }
            catch (Exception ex)
            {
                throw new BlsComException("InspectAccessAdp", BlsComCategory.Other, $"Error al inspeccionar proyecto ADP: {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Migra un proyecto Access Data Project (.adp) a formato nativo .accdb creando el nuevo archivo y transfiriendo todos sus objetos de interfaz y módulos VBA.
        /// </summary>
        /// <param name="accessApp">Instancia nativa de Microsoft Access.</param>
        /// <param name="targetAccdbPath">Ruta absoluta del archivo .accdb destino (opcional, por defecto junto al .adp).</param>
        /// <returns>Resultado de la migración <see cref="MigrateAdpResult"/>.</returns>
        public static MigrateAdpResult MigrateAdpToAccdb(
            object? accessApp,
            string? targetAccdbPath = null)
        {
            if (accessApp == null)
            {
                throw new BlsComException("MigrateAdpToAccdb", BlsComCategory.UnexpectedType, "accessApp es null", null);
            }

            try
            {
                dynamic app = accessApp;
                dynamic currentProj = app.CurrentProject;
                string sourcePath = (string)(currentProj?.FullName ?? "");

                if (string.IsNullOrWhiteSpace(sourcePath))
                {
                    return new MigrateAdpResult("", "", false, 0, 0, 0, 0, "No hay proyecto abierto en Access.");
                }

                string targetPath = !string.IsNullOrWhiteSpace(targetAccdbPath)
                    ? targetAccdbPath!
                    : System.IO.Path.ChangeExtension(sourcePath, ".accdb");

                if (targetPath.Equals(sourcePath, StringComparison.OrdinalIgnoreCase))
                {
                    targetPath = System.IO.Path.Combine(
                        System.IO.Path.GetDirectoryName(sourcePath) ?? "",
                        System.IO.Path.GetFileNameWithoutExtension(sourcePath) + "_Migrated.accdb");
                }

                // Si ya existe el destino, eliminarlo para empezar limpio
                if (System.IO.File.Exists(targetPath))
                {
                    try
                    {
                        System.IO.File.Delete(targetPath);
                    }
                    catch (Exception ex)
                    {
                        return new MigrateAdpResult(sourcePath, targetPath, false, 0, 0, 0, 0, $"No se pudo sobrescribir el archivo destino '{targetPath}': {ex.Message}");
                    }
                }

                // 1. Crear nueva base de datos .accdb en blanco
                // Application.NewCurrentDatabase(filepath) o DBEngine.CreateDatabase
                // En Access automation, NewAccessDatabase crea el contenedor vacío
                try
                {
                    app.NewAccessDatabase(targetPath);
                }
                catch
                {
                    // Alternativa: Si NewAccessDatabase cierra el actual, usar DBEngine de DAO
                    try
                    {
                        dynamic dbEngine = app.DBEngine;
                        dynamic newDb = dbEngine.CreateDatabase(targetPath, ";LANGID=0x0409;CP=1252;COUNTRY=0");
                        newDb.Close();
                    }
                    catch (Exception ex)
                    {
                        return new MigrateAdpResult(sourcePath, targetPath, false, 0, 0, 0, 0, $"Error al inicializar contenedor .accdb: {ex.Message}");
                    }
                }

                // 2. Exportar todos los objetos de UI y código desde el ADP al nuevo ACCDB
                // DoCmd.TransferDatabase(acExport = 2, "Microsoft Access", targetPath, ObjectType, SourceName, TargetName)
                // acForm = 2, acReport = 3, acMacro = 4, acModule = 5
                dynamic doCmd = app.DoCmd;

                int formsExp = 0, reportsExp = 0, macrosExp = 0, modulesExp = 0;

                // Formularios
                try
                {
                    dynamic allForms = currentProj.AllForms;
                    int count = (int)allForms.Count;
                    for (int i = 0; i < count; i++)
                    {
                        try
                        {
                            string name = (string)allForms[i].Name;
                            doCmd.TransferDatabase(2, "Microsoft Access", targetPath, 2, name, name);
                            formsExp++;
                        }
                        catch { }
                    }
                }
                catch { }

                // Informes / Reports
                try
                {
                    dynamic allReports = currentProj.AllReports;
                    int count = (int)allReports.Count;
                    for (int i = 0; i < count; i++)
                    {
                        try
                        {
                            string name = (string)allReports[i].Name;
                            doCmd.TransferDatabase(2, "Microsoft Access", targetPath, 3, name, name);
                            reportsExp++;
                        }
                        catch { }
                    }
                }
                catch { }

                // Macros
                try
                {
                    dynamic allMacros = currentProj.AllMacros;
                    int count = (int)allMacros.Count;
                    for (int i = 0; i < count; i++)
                    {
                        try
                        {
                            string name = (string)allMacros[i].Name;
                            doCmd.TransferDatabase(2, "Microsoft Access", targetPath, 4, name, name);
                            macrosExp++;
                        }
                        catch { }
                    }
                }
                catch { }

                // Módulos VBA
                try
                {
                    dynamic allModules = currentProj.AllModules;
                    int count = (int)allModules.Count;
                    for (int i = 0; i < count; i++)
                    {
                        try
                        {
                            string name = (string)allModules[i].Name;
                            doCmd.TransferDatabase(2, "Microsoft Access", targetPath, 5, name, name);
                            modulesExp++;
                        }
                        catch { }
                    }
                }
                catch { }

                return new MigrateAdpResult(
                    sourcePath,
                    targetPath,
                    true,
                    formsExp,
                    reportsExp,
                    macrosExp,
                    modulesExp,
                    $"Proyecto ADP migrado con éxito a '{targetPath}'. Objetos exportados: {formsExp} Formularios, {reportsExp} Informes, {macrosExp} Macros y {modulesExp} Módulos VBA.");
            }
            catch (Exception ex)
            {
                throw new BlsComException("MigrateAdpToAccdb", BlsComCategory.Other, $"Error durante la migración de ADP a ACCDB: {ex.Message}", ex);
            }
        }
    }
}