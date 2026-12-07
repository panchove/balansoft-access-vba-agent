// Copyright © 2026 Balansoft
// SPDX-License-Identifier: LGPL-3.0-or-later
// Standard: ISO/IEC 25010:2023 / ISO/IEC 26514:2022
// Architecture Reference: ADR-008-NIM-TERMINAL.md

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Balansoft.AIAddin.Helpers;
using Balansoft.AIAddin.UI.Nim;
using Balansoft.AIAddin.VbeIntegration;

namespace Balansoft.AIAddin.UI;

/// <summary>
/// Terminal interactiva WinForms para Nvidia NIM embebida en el VBE de Microsoft Access según ADR-008.
/// Implementa UI responsiva de doble panel (conversación y visor de código VBA) y ciclo de turnos asíncronos.
/// Cumple con los requisitos de usabilidad y robustez de ISO/IEC 25010.
/// </summary>
public sealed class BlsNimTerminal : Form, IBlsNimSink
{
    static BlsNimTerminal()
    {
        AppDomain.CurrentDomain.AssemblyResolve += ResolveAddinAssembly;
    }

    private static Assembly? ResolveAddinAssembly(object? sender, ResolveEventArgs args)
    {
        try
        {
            var requestedName = new AssemblyName(args.Name).Name;
            if (string.IsNullOrEmpty(requestedName)) return null;

            string? addinDir = null;
            var location = typeof(BlsNimTerminal).Assembly.Location;
            if (!string.IsNullOrEmpty(location))
            {
                addinDir = Path.GetDirectoryName(location);
            }
            else
            {
                var codeBase = typeof(BlsNimTerminal).Assembly.CodeBase;
                if (!string.IsNullOrEmpty(codeBase))
                {
                    var uri = new Uri(codeBase);
                    addinDir = Path.GetDirectoryName(uri.LocalPath);
                }
            }

            if (string.IsNullOrEmpty(addinDir)) return null;

            var targetFile = Path.Combine(addinDir, requestedName + ".dll");
            if (File.Exists(targetFile))
            {
                return Assembly.LoadFrom(targetFile);
            }
        }
        catch { }
        return null;
    }

    private const int MaxSelectionLength = 32 * 1024; // 32 KB

    /// <summary>Tope de vueltas de herramientas por turno, para no entrar en bucle infinito.</summary>
    private static int MaxToolIterations => Balansoft.AIAddin.Helpers.BlsSettings.Current.MaxToolIterations;

    /// <summary>Timeout global del turno: sustituye al timeout por chunk que se reiniciaba (BalanceSoft-003).</summary>
    private static readonly TimeSpan TurnTimeout = TimeSpan.FromMinutes(5);

    private readonly IBlsNimClient _nimClient;
    private readonly IBlsBridgeClient _bridgeClient;
    private readonly IBlsChatHistory _history;
    private readonly IBlsSecureStore _secureStore;
    private readonly IBlsVbe _vbe;
    private readonly IBlsLogger _logger;
    private readonly IVbeContextProvider _vbeContext;
    private readonly ISystemPromptBuilder _promptBuilder;
    private readonly IUserInputDialog _userInputDialog;

    // F2 — fail-safe y supervisión humana (Pilares 3 y 4).
    private readonly BlsSafetyGate _safetyGate;
    private readonly BlsToolAuthorizationRegistry _authorization;
    private readonly BlsToolRiskPolicy _riskPolicy = new();


    // F5 — privacidad: consentimiento antes de enviar datos a NIM (R-03).
    private readonly BlsPiiConsentGate _piiConsentGate;

    private CancellationTokenSource? _currentTurnCts;
    private HistoryDocument? _currentDoc;
    private bool _isDisposed;

    // Estado del turno en curso (accedido desde el hilo de streaming y el de UI)
    private readonly object _turnSync = new object();
    private readonly object _uiTextSync = new object();
    private readonly StringBuilder _pendingUiText = new StringBuilder();
    private bool _uiFlushScheduled;
    private readonly List<ToolCallComplete> _pendingToolCalls = new List<ToolCallComplete>();
    private readonly StringBuilder _assistantBuffer = new StringBuilder();
    private readonly Dictionary<string, ListViewItem> _toolRows = new Dictionary<string, ListViewItem>(StringComparer.Ordinal);
    private ListViewItem? _assistantRow;
    private bool _modelCompleted;
    private bool _turnFailed;
    private string? _terminalState;

    // Controles UI
    private SplitContainer _mainSplit = null!;
    private SplitContainer _topSplit = null!;
    private ComboBox _cmbSessions = null!;
    private Button _btnNuevaSesion = null!;
    private Button _btnEliminarSesion = null!;
    private Label _lblLanguage = null!;
    private ComboBox _cmbLanguage = null!;
    private Label _lblDetalleTitulo = null!;
    private ListView _conversation = null!;
    private RichTextBox _txtDetalle = null!;
    private Button _btnCopiarDetalle = null!;
    private Button _btnLimpiarDetalle = null!;
    private FlowLayoutPanel _commandBar = null!;
    private TextBox _input = null!;
    private Button _btnEnviar = null!;
    private Button _btnDetener = null!;
    private Button _btnKillSwitch = null!;
        private Button _btnSettings = null!;
    private Label _lblStatus = null!;
    private Label _lblAiDisclosure = null!;
    private bool _loadingSessions;

    // Singleton débil para una sola terminal
    private static WeakReference<BlsNimTerminal>? _instanceRef;

    public BlsNimTerminal(
        IBlsNimClient nimClient,
        IBlsBridgeClient bridgeClient,
        IBlsChatHistory history,
        IBlsSecureStore secureStore,
        IBlsVbe vbe,
        IBlsLogger logger,
        IVbeContextProvider vbeContext,
        ISystemPromptBuilder promptBuilder,
        IUserInputDialog userInputDialog,
        BlsToolAuthorizationRegistry authorization,
        BlsSafetyGate safetyGate,
        Func<BlsApprovalRequest, bool>? approvalPrompt = null,
        Func<BlsPiiConsentRequest, bool>? piiConsentPrompt = null)
    {
        BlsSettings.Load().Apply();
        _nimClient = BlsContract.RequiresNotNull(nimClient, nameof(nimClient));
        _bridgeClient = BlsContract.RequiresNotNull(bridgeClient, nameof(bridgeClient));
        _history = BlsContract.RequiresNotNull(history, nameof(history));
        _secureStore = BlsContract.RequiresNotNull(secureStore, nameof(secureStore));
        _vbe = BlsContract.RequiresNotNull(vbe, nameof(vbe));
        _logger = BlsContract.RequiresNotNull(logger, nameof(logger));
        _vbeContext = BlsContract.RequiresNotNull(vbeContext, nameof(vbeContext));
        _promptBuilder = BlsContract.RequiresNotNull(promptBuilder, nameof(promptBuilder));
        _userInputDialog = BlsContract.RequiresNotNull(userInputDialog, nameof(userInputDialog));
        _authorization = BlsContract.RequiresNotNull(authorization, nameof(authorization));
        _safetyGate = BlsContract.RequiresNotNull(safetyGate, nameof(safetyGate));
        _piiConsentGate = new BlsPiiConsentGate(
            piiConsentPrompt ?? DefaultPiiConsentPrompt,
            _logger);

        InitializeComponent();
        _logger.Info("BlsNimTerminal", "Terminal creada");
    }

    /// <summary>
    /// Abre la terminal o enfoca la existente.
    /// </summary>
    public static BlsNimTerminal ShowOrFocus(
        IWin32Window owner,
        IBlsNimClient nimClient,
        IBlsBridgeClient bridgeClient,
        IBlsChatHistory history,
        IBlsSecureStore secureStore,
        IBlsVbe vbe,
        IBlsLogger logger,
        IVbeContextProvider vbeContext,
        ISystemPromptBuilder promptBuilder,
        IUserInputDialog userInputDialog,
        BlsToolAuthorizationRegistry authorization,
        BlsSafetyGate safetyGate)
    {
        BlsNimTerminal? existing = null;
        if (_instanceRef?.TryGetTarget(out existing) == true && existing != null && !existing.IsDisposed)
        {
            existing.Activate();
            return existing;
        }

        var terminal = new BlsNimTerminal(
            nimClient,
            bridgeClient,
            history,
            secureStore,
            vbe,
            logger,
            vbeContext,
            promptBuilder,
            userInputDialog,
            authorization,
            safetyGate);

        _instanceRef = new WeakReference<BlsNimTerminal>(terminal);
        if (owner != null && owner.Handle != IntPtr.Zero)
        {
            terminal.Show(owner);
        }
        else
        {
            terminal.Show();
        }
        terminal.BringToFront();
        terminal.Activate();
        return terminal;
    }

    private void InitializeComponent()
    {
        // Configuracion del Form
        Text = BlsStrings.Get("AppTitle") + " v" + BlsVersion.Current;
        Size = new Size(1000, 700);
        MinimumSize = new Size(750, 480);
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        MinimizeBox = true;
        MaximizeBox = true;
        FormBorderStyle = FormBorderStyle.Sizable;
        KeyPreview = true;

        try
        {
            using var iconStream = typeof(BlsNimTerminal).Assembly.GetManifestResourceStream("Balansoft.AIAddin.Access.Resources.NimTerminal.ico");
            if (iconStream != null)
            {
                Icon = new Icon(iconStream);
            }
        }
        catch
        {
            // Icono opcional si el recurso o soporte GDI no estuviese disponible
        }

        // SplitContainer principal (Horizontal: Arriba paneles de conversación y detalle, Abajo entrada de texto)
        _mainSplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            FixedPanel = FixedPanel.Panel2,
            SplitterWidth = 4,
            IsSplitterFixed = false
        };

        // SplitContainer superior (Vertical: Izquierda lista de conversación, Derecha detalle y visor de código)
        _topSplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            FixedPanel = FixedPanel.Panel2,
            SplitterWidth = 4,
            IsSplitterFixed = false
        };

        // Panel izquierdo: ListView de conversación
        _conversation = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = false,
            HideSelection = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            MultiSelect = false,
            Scrollable = true,
            Font = new Font("Segoe UI", 9F)
        };
        _conversation.Columns.Add(BlsStrings.Get("ColumnRole"), 85);
        _conversation.Columns.Add(BlsStrings.Get("ColumnMessage"), 440);
        _conversation.SelectedIndexChanged += OnConversationSelectedIndexChanged;

        _conversation.Resize += (s, e) =>
        {
            if (_conversation.Columns.Count > 1)
            {
                int remaining = _conversation.ClientSize.Width - _conversation.Columns[0].Width - SystemInformation.VerticalScrollBarWidth - 4;
                if (remaining > 100)
                {
                    _conversation.Columns[1].Width = remaining;
                }
            }
        };

        // Panel contenedor izquierdo: Barra de sesiones + lista de conversación
        var leftPanel = new Panel
        {
            Dock = DockStyle.Fill
        };

        var sessionBar = new Panel
        {
            Dock = DockStyle.Top,
            Height = 32,
            Padding = new Padding(0, 0, 0, 4)
        };

        _btnNuevaSesion = new Button
        {
            Text = BlsStrings.Get("BtnNewSession"),
            Dock = DockStyle.Right,
            Width = 75,
            Height = 26,
            Font = new Font("Segoe UI", 8.5F)
        };
        _btnNuevaSesion.Click += OnNuevaSesionClick;

        _btnEliminarSesion = new Button
        {
            Text = BlsStrings.Get("BtnDeleteSession"),
            Dock = DockStyle.Right,
            Width = 70,
            Height = 26,
            Font = new Font("Segoe UI", 8.5F),
            Enabled = false
        };
        _btnEliminarSesion.Click += OnEliminarSesionClick;

        _cmbSessions = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            Font = new Font("Segoe UI", 9F)
        };
        _cmbSessions.SelectedIndexChanged += OnSessionsSelectedIndexChanged;

        sessionBar.Controls.Add(_cmbSessions);
        sessionBar.Controls.Add(_btnEliminarSesion);
        sessionBar.Controls.Add(_btnNuevaSesion);

        _lblLanguage = new Label
        {
            Text = BlsStrings.Get("LangLabel"),
            Dock = DockStyle.Right,
            Width = 55,
            Height = 26,
            Font = new Font("Segoe UI", 8.5F),
            TextAlign = ContentAlignment.MiddleRight
        };
        _cmbLanguage = new ComboBox
        {
            Dock = DockStyle.Right,
            Width = 90,
            Height = 26,
            Font = new Font("Segoe UI", 9F),
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        foreach (var lang in BlsStrings.GetSupportedLanguages())
        {
            _cmbLanguage.Items.Add(lang);
        }
        _cmbLanguage.SelectedItem = BlsStrings.CurrentLanguage;
        _cmbLanguage.SelectedIndexChanged += OnLanguageChanged;

        sessionBar.Controls.Add(_lblLanguage);
        sessionBar.Controls.Add(_cmbLanguage);

        leftPanel.Controls.Add(_conversation);
        leftPanel.Controls.Add(sessionBar);
        _conversation.BringToFront();

        _topSplit.Panel1.Controls.Add(leftPanel);

        // Panel derecho: Detalle del mensaje y visor de código
        var rightPanel = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(6, 4, 6, 6)
        };

        _lblDetalleTitulo = new Label
        {
            Text = BlsStrings.Get("DetailTitle"),
            Dock = DockStyle.Top,
            Height = 24,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Segoe UI", 8.5F, FontStyle.Regular),
            ForeColor = Color.FromArgb(50, 50, 50)
        };

        _txtDetalle = new RichTextBox
        {
            Dock = DockStyle.Fill,
            Font = new Font("Consolas", 10F),
            BackColor = Color.White,
            ForeColor = Color.FromArgb(30, 30, 30),
            ScrollBars = RichTextBoxScrollBars.Both,
            WordWrap = true,
            BorderStyle = BorderStyle.Fixed3D
        };

        var detailButtonsPanel = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 36,
            Padding = new Padding(0, 6, 0, 0)
        };

        _btnCopiarDetalle = new Button
        {
            Text = BlsStrings.Get("BtnCopyDetail"),
            Width = 115,
            Height = 28,
            Location = new Point(0, 4),
            Font = new Font("Segoe UI", 9F)
        };
        _btnCopiarDetalle.Click += OnCopiarDetalleClick;

        _btnLimpiarDetalle = new Button
        {
            Text = BlsStrings.Get("BtnClearDetail"),
            Width = 115,
            Height = 28,
            Location = new Point(125, 4),
            Font = new Font("Segoe UI", 9F)
        };
        _btnLimpiarDetalle.Click += OnLimpiarDetalleClick;

        detailButtonsPanel.Controls.Add(_btnCopiarDetalle);
        detailButtonsPanel.Controls.Add(_btnLimpiarDetalle);

        rightPanel.Controls.Add(_txtDetalle);
        rightPanel.Controls.Add(_lblDetalleTitulo);
        rightPanel.Controls.Add(detailButtonsPanel);
        _txtDetalle.BringToFront();

        _topSplit.Panel2.Controls.Add(rightPanel);
        _mainSplit.Panel1.Controls.Add(_topSplit);

        // Panel inferior: input + controles
        var bottomPanel = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(6)
        };

        var bottomControls = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 34,
            Padding = new Padding(0, 4, 0, 0)
        };

        _btnDetener = new Button
        {
            Text = BlsStrings.Get("BtnStop"),
            Dock = DockStyle.Right,
            Enabled = false,
            Width = 85,
            Height = 28,
            Font = new Font("Segoe UI", 9F)
        };

        _btnEnviar = new Button
        {
            Text = BlsStrings.Get("BtnSend"),
            Dock = DockStyle.Right,
            Width = 85,
            Height = 28,
            Font = new Font("Segoe UI", 9F)
        };

        // F2 — Kill switch: detiene TODA la actividad IA hasta reactivación explícita.
        _btnKillSwitch = new Button
        {
            Text = BlsStrings.Get("BtnSafety"),
            Dock = DockStyle.Right,
            Width = 95,
            Height = 28,
            Font = new Font("Segoe UI", 9F, FontStyle.Bold),
            BackColor = Color.MistyRose
        };
        _btnKillSwitch.Click += OnKillSwitchClick;
        _btnSettings = new Button
        {
            Text = BlsStrings.Get("BtnSettings"),
            Dock = DockStyle.Right,
            Width = 90,
            Height = 28,
            Font = new Font("Segoe UI", 9F)
        };
        _btnSettings.Click += OnSettingsClick;

        _lblStatus = new Label
        {
            Text = BlsStrings.Get("StatusReady"),
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.DimGray,
            Font = new Font("Segoe UI", 8.5F, FontStyle.Italic)
        };

        // En WinForms Dock=Right, el primero agregado queda al extremo derecho
        bottomControls.Controls.Add(_lblStatus);
        bottomControls.Controls.Add(_btnEnviar);
        bottomControls.Controls.Add(_btnDetener);
        bottomControls.Controls.Add(_btnKillSwitch);
        bottomControls.Controls.Add(_btnSettings);

        // Botonera de comandos rápidos (Slash Commands)
        _commandBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 30,
            Padding = new Padding(0, 0, 0, 4),
            WrapContents = false,
            AutoScroll = true
        };

        AddQuickCommandButton("/explain", BlsStrings.Get("TooltipExplain"), () => ExecuteQuickCommand("/explain"));
        AddQuickCommandButton("/doc", BlsStrings.Get("TooltipDoc"), () => ExecuteQuickCommand("/doc"));
        AddQuickCommandButton("/refactor", BlsStrings.Get("TooltipRefactor"), () => ExecuteQuickCommand("/refactor"));
        AddQuickCommandButton("/test", BlsStrings.Get("TooltipTest"), () => ExecuteQuickCommand("/test"));
        AddQuickCommandButton("/context", BlsStrings.Get("TooltipContext"), () => ExecuteQuickCommand("/context"));
        AddQuickCommandButton("/clear", BlsStrings.Get("TooltipClear"), () => ExecuteQuickCommand("/clear"));

        _input = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            AcceptsReturn = true,
            ScrollBars = ScrollBars.Vertical,
            Font = new Font("Consolas", 10F),
            AcceptsTab = false
        };

        _input.PreviewKeyDown += OnInputPreviewKeyDown;
        _input.KeyDown += OnInputKeyDown;
        _btnDetener.Click += OnDetenerClick;
        _btnEnviar.Click += (s, e) => OnSendClick(this, EventArgs.Empty);

        bottomPanel.Controls.Add(_input);
        bottomPanel.Controls.Add(_commandBar);
        bottomPanel.Controls.Add(bottomControls);
        _input.BringToFront();

        _mainSplit.Panel2.Controls.Add(bottomPanel);
        Controls.Add(_mainSplit);

        // Divulgación persistente de identidad IA (EU AI Act Art. 50 / Pilar 5).
        // Se agrega después del Fill para que WinForms lo acople arriba sin reducir el área útil.
        _lblAiDisclosure = new Label
        {
            Text = BlsStrings.Get("AiDisclosure"),
            Dock = DockStyle.Top,
            Height = 22,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.DimGray,
            BackColor = Color.LightYellow,
            Padding = new Padding(6, 0, 6, 0),
            Font = new Font("Segoe UI", 8F)
        };
        Controls.Add(_lblAiDisclosure);

        // Ajuste seguro de paneles y SplitterDistance una vez que el formulario ha determinado su tamaño de cliente
        Shown += (s, e) =>
        {
            try
            {
                int availableHeight = _mainSplit.Height;
                if (availableHeight >= 370)
                {
                    _mainSplit.Panel1MinSize = 250;
                    _mainSplit.Panel2MinSize = 120;
                    int desiredHeight = availableHeight - 160;
                    if (desiredHeight >= _mainSplit.Panel1MinSize && desiredHeight <= availableHeight - _mainSplit.Panel2MinSize)
                    {
                        _mainSplit.SplitterDistance = desiredHeight;
                    }
                }

                int availableWidth = _topSplit.Width;
                if (availableWidth >= 520)
                {
                    _topSplit.Panel1MinSize = 260;
                    _topSplit.Panel2MinSize = 260;
                    int desiredWidth = Math.Max(_topSplit.Panel1MinSize, (int)(availableWidth * 0.55));
                    if (desiredWidth <= availableWidth - _topSplit.Panel2MinSize)
                    {
                        _topSplit.SplitterDistance = desiredWidth;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Warn("BlsNimTerminal", "Aviso en ajuste inicial de divisores: " + ex.Message);
            }
        };

        // Eventos
        KeyDown += OnFormKeyDown;
        FormClosing += OnFormClosing;
        Load += OnLoad;
    }

    private void OnConversationSelectedIndexChanged(object? sender, EventArgs e)
    {
        if (_conversation.SelectedItems.Count > 0)
        {
            var item = _conversation.SelectedItems[0];
            var fullContent = item.Tag as string;
            if (string.IsNullOrEmpty(fullContent))
            {
                fullContent = item.SubItems.Count > 1 ? item.SubItems[1].Text : item.Text;
            }

            SetDetailContent(fullContent ?? string.Empty);
            _lblStatus.Text = BlsStrings.Get("StatusViewingDetail");
        }
    }

    private void OnCopiarDetalleClick(object? sender, EventArgs e)
    {
        try
        {
            if (!string.IsNullOrEmpty(_txtDetalle.Text))
            {
                Clipboard.SetText(_txtDetalle.Text);
                _lblStatus.Text = BlsStrings.Get("StatusDetailCopied");
            }
        }
        catch (Exception ex)
        {
            _logger.Warn("BlsNimTerminal", "No se pudo copiar al portapapeles: " + ex.Message);
        }
    }

    private void OnLimpiarDetalleClick(object? sender, EventArgs e)
    {
        _txtDetalle.Clear();
        if (_conversation.SelectedItems.Count > 0)
        {
            _conversation.SelectedItems.Clear();
        }
        _lblStatus.Text = BlsStrings.Get("StatusReady");
    }

    private static readonly System.Text.RegularExpressions.Regex VbaKeywordRegex = new System.Text.RegularExpressions.Regex(
        @"\b(Option|Compare|Database|Explicit|Function|Sub|End|As|Integer|String|Boolean|Long|Double|Single|Byte|Date|Currency|Object|Variant|Dim|Set|Let|If|Then|Else|ElseIf|For|To|Step|Next|While|Wend|Do|Loop|Until|Select|Case|Exit|Public|Private|Friend|Static|Const|True|False|Nothing|Null|Empty|With|ByVal|ByRef|Call|On|Error|GoTo|Resume|New)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex VbaCommentRegex = new System.Text.RegularExpressions.Regex(
        @"('|[Rr][Ee][Mm]\s).*$",
        System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex VbaStringRegex = new System.Text.RegularExpressions.Regex(
        @"""[^""\r\n]*""",
        System.Text.RegularExpressions.RegexOptions.Compiled);

    private void SetDetailContent(string rawText)
    {
        if (_txtDetalle == null || _txtDetalle.IsDisposed) return;

        _txtDetalle.SuspendLayout();
        try
        {
            _txtDetalle.Clear();
            if (string.IsNullOrEmpty(rawText)) return;

            var formatted = FormatMessageDetail(rawText);
            _txtDetalle.Text = formatted;

            HighlightVbaSyntax(_txtDetalle);
        }
        finally
        {
            _txtDetalle.SelectionStart = 0;
            _txtDetalle.SelectionLength = 0;
            _txtDetalle.ResumeLayout();
        }
    }

    private static string FormatMessageDetail(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;

        var text = input.Trim();

        // 1. Si es un literal JSON de tipo string ("Option Compare..."), deserializar a texto real
        if (text.Length >= 2 && text.StartsWith("\"") && text.EndsWith("\""))
        {
            try
            {
                var unescaped = JsonSerializer.Deserialize<string>(text);
                if (unescaped != null)
                {
                    text = unescaped;
                }
            }
            catch
            {
                // Conservar original si no fuera JSON válido
            }
        }
        // 2. Si es un objeto o array JSON, formatearlo identado
        else if ((text.StartsWith("{") && text.EndsWith("}")) || (text.StartsWith("[") && text.EndsWith("]")))
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind == JsonValueKind.String)
                {
                    text = doc.RootElement.GetString() ?? text;
                }
                else
                {
                    text = JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions
                    {
                        WriteIndented = true
                    });
                }
            }
            catch
            {
                // Conservar texto original si el parseo falla
            }
        }

        // 3. Normalizar saltos de línea a CRLF de Windows
        return text.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");
    }

    private static void HighlightVbaSyntax(RichTextBox rtb)
    {
        var text = rtb.Text;
        if (string.IsNullOrEmpty(text)) return;

        rtb.SelectAll();
        rtb.SelectionColor = Color.FromArgb(30, 30, 30);

        foreach (System.Text.RegularExpressions.Match m in VbaKeywordRegex.Matches(text))
        {
            rtb.Select(m.Index, m.Length);
            rtb.SelectionColor = Color.Navy;
        }

        foreach (System.Text.RegularExpressions.Match m in VbaStringRegex.Matches(text))
        {
            rtb.Select(m.Index, m.Length);
            rtb.SelectionColor = Color.DarkRed;
        }

        foreach (System.Text.RegularExpressions.Match m in VbaCommentRegex.Matches(text))
        {
            rtb.Select(m.Index, m.Length);
            rtb.SelectionColor = Color.DarkGreen;
        }

        var optDb = "Option Compare Database";
        var idxDb = text.IndexOf(optDb, StringComparison.OrdinalIgnoreCase);
        if (idxDb >= 0)
        {
            rtb.Select(idxDb, optDb.Length);
            rtb.SelectionColor = Color.DarkCyan;
        }

        var optExp = "Option Explicit";
        var idxExp = text.IndexOf(optExp, StringComparison.OrdinalIgnoreCase);
        if (idxExp >= 0)
        {
            rtb.Select(idxExp, optExp.Length);
            rtb.SelectionColor = Color.DarkCyan;
        }
    }

    private async void OnLoad(object? sender, EventArgs e)
    {
        try
        {
            var projectKeyInfo = _vbe.GetProjectKey();
            _lblStatus.Text = projectKeyInfo.Ephemeral ? BlsStrings.Get("MsgHistoryNotPersistent") : BlsStrings.Get("StatusReady");
            if (projectKeyInfo.Ephemeral)
            {
                _lblStatus.ForeColor = Color.Orange;
            }

            await RefreshSessionsListAsync(selectSessionId: null);

            // Verificar API key
            if (!_secureStore.TryGetApiKey(out _))
            {
                await PromptForApiKeyAsync();
            }
        }
        catch (Exception ex)
        {
            _logger.Error("BlsNimTerminal", "Error en carga inicial", ex);
            AppendError(BlsStrings.Get("MsgErrorInitializing"));
        }
    }

    private async Task RefreshSessionsListAsync(string? selectSessionId)
    {
        var projectKeyInfo = _vbe.GetProjectKey();
        _loadingSessions = true;
        try
        {
            _cmbSessions.Items.Clear();
            var sessions = await _history.ListSessionsAsync(projectKeyInfo.Key, CancellationToken.None);

            foreach (var s in sessions)
            {
                _cmbSessions.Items.Add(s);
            }

            if (sessions.Count > 0)
            {
                int indexToSelect = 0;
                if (!string.IsNullOrEmpty(selectSessionId))
                {
                    var found = sessions.Select((s, i) => new { s, i }).FirstOrDefault(x => x.s.Id == selectSessionId);
                    if (found != null) indexToSelect = found.i;
                }
                _cmbSessions.SelectedIndex = indexToSelect;
                var selectedMeta = (SessionMetadata)_cmbSessions.SelectedItem!;
                _currentDoc = await _history.LoadSessionAsync(projectKeyInfo.Key, selectedMeta.Id, CancellationToken.None);
                _btnEliminarSesion.Enabled = true;
            }
            else
            {
                _currentDoc = await _history.CreateSessionAsync(projectKeyInfo.Key, BlsStrings.Get("SessionInitialTitle"), CancellationToken.None);
                _cmbSessions.Items.Add(new SessionMetadata
                {
                    Id = _currentDoc.SessionId,
                    Title = _currentDoc.Title,
                    CreatedAtUtc = _currentDoc.CreatedUtc,
                    UpdatedAtUtc = _currentDoc.UpdatedUtc,
                    MessageCount = 0
                });
                _cmbSessions.SelectedIndex = 0;
                _btnEliminarSesion.Enabled = true;
            }

            RenderHistory(_currentDoc);
        }
        finally
        {
            _loadingSessions = false;
        }
    }

    private async void OnSessionsSelectedIndexChanged(object? sender, EventArgs e)
    {
        if (_loadingSessions || _cmbSessions.SelectedItem is not SessionMetadata meta) return;

        _btnEliminarSesion.Enabled = true;

        try
        {
            // Guardar cualquier estado de la sesión previa
            if (_currentDoc != null)
            {
                await _history.FlushAsync(CancellationToken.None);
            }

            var projectKeyInfo = _vbe.GetProjectKey();
            _currentDoc = await _history.LoadSessionAsync(projectKeyInfo.Key, meta.Id, CancellationToken.None);
            RenderHistory(_currentDoc);
            _lblStatus.Text = BlsStrings.Get("MsgSessionLoaded", meta.Title);
        }
        catch (Exception ex)
        {
            _logger.Error("BlsNimTerminal", "Error cambiando de sesión", ex);
            AppendError(BlsStrings.Get("MsgErrorChangingSession", ex.Message));
        }
    }

    private async void OnNuevaSesionClick(object? sender, EventArgs e)
    {
        if (_currentTurnCts != null)
        {
            MessageBox.Show(BlsStrings.Get("MsgTurnInProgress", "crear una nueva sesión"), BlsStrings.Get("AppTitle"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            if (_currentDoc != null)
            {
                await _history.FlushAsync(CancellationToken.None);
            }

            var projectKeyInfo = _vbe.GetProjectKey();
            var newDoc = await _history.CreateSessionAsync(projectKeyInfo.Key, BlsStrings.Get("MsgSessionCreated"), CancellationToken.None);
            await RefreshSessionsListAsync(newDoc.SessionId);
            _lblStatus.Text = BlsStrings.Get("MsgSessionCreated");
            _input.Focus();
        }
        catch (Exception ex)
        {
            _logger.Error("BlsNimTerminal", "Error creando nueva sesión", ex);
            AppendError(BlsStrings.Get("MsgErrorCreatingSession", ex.Message));
        }
    }

    private async void OnEliminarSesionClick(object? sender, EventArgs e)
    {
        if (_currentTurnCts != null)
        {
            MessageBox.Show(BlsStrings.Get("MsgTurnInProgress", "eliminar la sesión"), BlsStrings.Get("AppTitle"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (_cmbSessions.SelectedItem is not SessionMetadata meta)
        {
            MessageBox.Show(BlsStrings.Get("MsgSelectSession", "eliminar"), BlsStrings.Get("AppTitle"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var confirm = MessageBox.Show(
            BlsStrings.Get("MsgConfirmDelete", meta.Title),
            BlsStrings.Get("MsgConfirmDeleteTitle", BlsStrings.Get("AppTitle")),
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);

        if (confirm != DialogResult.Yes)
            return;

        try
        {
            if (_currentDoc != null && _currentDoc.SessionId == meta.Id)
            {
                await _history.FlushAsync(CancellationToken.None);
            }

            var projectKeyInfo = _vbe.GetProjectKey();
            await _history.DeleteSessionAsync(projectKeyInfo.Key, meta.Id, CancellationToken.None);

            // Si la sesión eliminada era la actual, recargar lista (creará una nueva si queda vacía)
            if (_currentDoc != null && _currentDoc.SessionId == meta.Id)
            {
                await RefreshSessionsListAsync(selectSessionId: null);
            }
            else
            {
                await RefreshSessionsListAsync(selectSessionId: _currentDoc?.SessionId);
            }

            _lblStatus.Text = BlsStrings.Get("MsgSessionDeleted", meta.Title);
            _input.Focus();
        }
        catch (Exception ex)
        {
            _logger.Error("BlsNimTerminal", "Error eliminando sesión", ex);
            AppendError(BlsStrings.Get("MsgErrorDeletingSession", ex.Message));
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_cmbLanguage.SelectedItem is not string lang) return;

        try
        {
            BlsStrings.CurrentLanguage = lang;
            var prefs = BlsSettings.Load();
            prefs.Language = lang;
            prefs.Save();

            // Refresh all localized UI texts
            Text = BlsStrings.Get("AppTitle") + " v" + BlsVersion.Current;
            _lblLanguage.Text = BlsStrings.Get("LangLabel");
            _btnNuevaSesion.Text = BlsStrings.Get("BtnNewSession");
            _btnEliminarSesion.Text = BlsStrings.Get("BtnDeleteSession");
            _btnCopiarDetalle.Text = BlsStrings.Get("BtnCopyDetail");
            _btnLimpiarDetalle.Text = BlsStrings.Get("BtnClearDetail");
            _btnDetener.Text = BlsStrings.Get("BtnStop");
            _btnEnviar.Text = BlsStrings.Get("BtnSend");
            _btnKillSwitch.Text = BlsStrings.Get(
                _safetyGate.IsTripped ? "BtnSafetyReset" : "BtnSafety");
            _btnSettings.Text = BlsStrings.Get("BtnSettings");
            _lblStatus.Text = BlsStrings.Get("StatusReady");
            _lblAiDisclosure.Text = BlsStrings.Get("AiDisclosure");

            // Refresh session list and detail title
            _lblDetalleTitulo.Text = BlsStrings.Get("DetailTitle");
            RefreshSessionsListAsync(selectSessionId: _currentDoc?.SessionId).GetAwaiter().GetResult();

            // Refresh column headers of the conversation grid
            if (_conversation.Columns.Count >= 2)
            {
                _conversation.Columns[0].Text = BlsStrings.Get("ColumnRole");
                _conversation.Columns[1].Text = BlsStrings.Get("ColumnMessage");
            }
        }
        catch (Exception ex)
        {
            _logger.Error("BlsNimTerminal", "Error cambiando idioma", ex);
        }
    }

    private void AddQuickCommandButton(string command, string tooltip, Action action)
    {
        var btn = new Button
        {
            Text = command,
            AutoSize = true,
            Height = 24,
            Margin = new Padding(2, 0, 2, 0),
            Font = new Font("Segoe UI", 8F),
            Cursor = Cursors.Hand,
            FlatStyle = FlatStyle.System
        };

        var tip = new ToolTip();
        tip.SetToolTip(btn, tooltip);
        btn.Click += (s, e) => action();
        _commandBar.Controls.Add(btn);
    }

    private void ExecuteQuickCommand(string command)
    {
        if (_currentTurnCts != null) return;

        switch (command.ToLowerInvariant())
        {
            case "/explain":
                _input.Text = BlsStrings.Get("PromptExplain");
                OnSendClick(this, EventArgs.Empty);
                break;
            case "/doc":
                _input.Text = BlsStrings.Get("PromptDoc");
                OnSendClick(this, EventArgs.Empty);
                break;
            case "/refactor":
                _input.Text = BlsStrings.Get("PromptRefactor");
                OnSendClick(this, EventArgs.Empty);
                break;
            case "/test":
                _input.Text = BlsStrings.Get("PromptTest");
                OnSendClick(this, EventArgs.Empty);
                break;
            case "/context":
                ShowCurrentContextSummary();
                break;
            case "/clear":
                OnNuevaSesionClick(this, EventArgs.Empty);
                break;
            default:
                _input.Text = command + " ";
                _input.SelectionStart = _input.Text.Length;
                _input.Focus();
                break;
        }
    }

    private async void ShowCurrentContextSummary()
    {
        try
        {
            var ctx = await _vbeContext.GetAsync(CancellationToken.None);
            var mod = ctx.ActiveModuleName ?? BlsStrings.Get("MsgNoActiveModule");
            var tipo = ctx.ActiveModuleType ?? BlsStrings.Get("MsgUnknownModule");
            var selLen = ctx.SelectionText?.Length ?? 0;

            var msg = BlsStrings.Get("MsgContextHeader", mod, tipo, selLen, ctx.SelectionTruncated ? " [Truncado]" : "");
            AppendUserMessage("/context");
            AppendAssistantMessageDirect(msg);
        }
        catch (Exception ex)
        {
            AppendError(BlsStrings.Get("MsgContextError", ex.Message));
        }
    }

    private void AppendAssistantMessageDirect(string text)
    {
        var item = new ListViewItem(BlsStrings.Get("RoleAssistant")) { Tag = text };
        item.SubItems.Add(text);
        item.ForeColor = Color.DarkBlue;
        _conversation.Items.Add(item);
        item.Selected = true;
        SetDetailContent(text);
        ScrollToBottom();
    }

    private void OnInputPreviewKeyDown(object? sender, PreviewKeyDownEventArgs e)
    {
        if (e.KeyCode == Keys.Enter && !e.Shift)
        {
            e.IsInputKey = true;
        }
    }

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter && !e.Shift)
        {
            e.SuppressKeyPress = true;
            OnSendClick(this, EventArgs.Empty);
        }
        else if (e.KeyCode == Keys.Escape)
        {
            OnDetenerClick(this, EventArgs.Empty);
        }
    }

    private void OnFormKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            OnDetenerClick(this, EventArgs.Empty);
        }
    }

    private async void OnSendClick(object? sender, EventArgs e)
    {
        if (_currentTurnCts != null)
        {
            _logger.Warn("BlsNimTerminal", "Intento de envío ignorado: ya hay un turno activo en curso.");
            return;
        }

        // F2 — el kill switch se comprueba antes de iniciar cualquier turno.
        try
        {
            _safetyGate.EnsureAllowed();
        }
        catch (BlsSafetyTrippedException ex)
        {
            _logger.Warn("SAFETY", $"Turno bloqueado por kill switch: {ex.Message}");
            AppendError(BlsStrings.Get("MsgSafetyTripped", ex.Message));
            SetState(BlsStrings.Get("StatusError"));
            return;
        }

        var prompt = _input.Text.Trim();
        if (string.IsNullOrEmpty(prompt))
        {
            _logger.Info("BlsNimTerminal", "Intento de envío con texto vacío o en blanco.");
            return;
        }

        _input.Clear();

        // Si el usuario escribió un comando de barra inclinada directamente:
        if (prompt.Equals("/context", StringComparison.OrdinalIgnoreCase))
        {
            ShowCurrentContextSummary();
            return;
        }
        if (prompt.Equals("/clear", StringComparison.OrdinalIgnoreCase))
        {
            OnNuevaSesionClick(this, EventArgs.Empty);
            return;
        }
        if (prompt.Equals("/explain", StringComparison.OrdinalIgnoreCase))
        {
            ExecuteQuickCommand("/explain");
            return;
        }
        if (prompt.Equals("/doc", StringComparison.OrdinalIgnoreCase))
        {
            ExecuteQuickCommand("/doc");
            return;
        }
        if (prompt.Equals("/refactor", StringComparison.OrdinalIgnoreCase))
        {
            ExecuteQuickCommand("/refactor");
            return;
        }
        if (prompt.Equals("/test", StringComparison.OrdinalIgnoreCase))
        {
            ExecuteQuickCommand("/test");
            return;
        }

        _logger.Info("BlsNimTerminal", $"Enviando mensaje de usuario: {prompt.Substring(0, Math.Min(40, prompt.Length))}...");

        AppendUserMessage(prompt);

        _currentTurnCts = new CancellationTokenSource();
        _currentTurnCts.CancelAfter(TurnTimeout);
        _btnDetener.Enabled = true;
        _btnEnviar.Enabled = false;
        SetState(BlsStrings.Get("StatusThinking"));

        // F3 — un único ámbito envuelve el turno completo. AsyncLocal propaga
        // los IDs por await al cliente NIM, al bridge y a los handlers HITL.
        var turnScope = BlsCorrelationContext.Begin();
        _logger.Info(
            "AUDIT",
            $"Turno iniciado correlation_id={turnScope.CorrelationId} trace_id={turnScope.TraceId}");

        try
        {
            await RunTurnAsync(prompt, _currentTurnCts.Token);
            (_logger as IBlsSloAware)?.Metrics.RecordTurn(true);
        }
        catch (Exception ex)
        {
            (_logger as IBlsSloAware)?.Metrics.RecordTurn(false);
            _logger.Error("BlsNimTerminal", "Excepción en OnSendClick", ex);
            AppendError(BlsStrings.Get("MsgErrorPrefix", ex.Message));
            SetState(BlsStrings.Get("StatusError"));
        }
        finally
        {
            turnScope.Dispose();
        }
    }

    private void OnDetenerClick(object? sender, EventArgs e)
    {
        if (_currentTurnCts != null)
        {
            _currentTurnCts.Cancel();
            SetState("Cancelando...");
        }
    }

    /// <summary>
    private void OnSettingsClick(object? sender, EventArgs e)
    {
        using var dialog = new BlsSettingsForm(_secureStore, _nimClient);
        dialog.ShowDialog(this);
    }

    /// F2 — Kill switch. A diferencia de "Detener" (cancela un turno), esto bloquea
    /// TODAS las acciones de IA hasta una reactivación humana explícita (Pilar 3).
    /// </summary>
    private void OnKillSwitchClick(object? sender, EventArgs e)
    {
        if (_safetyGate.IsTripped)
        {
            _safetyGate.Reset();
            _logger.Info("SAFETY", "Kill switch desactivado por el usuario.");
            _btnKillSwitch.Text = BlsStrings.Get("BtnSafety");
            _btnKillSwitch.BackColor = Color.MistyRose;
            _btnEnviar.Enabled = _currentTurnCts == null;
            SetState(BlsStrings.Get("StatusReady"));
            return;
        }

        const string reason = "kill switch activado manualmente por el usuario";
        _safetyGate.Trip(reason);
        _currentTurnCts?.Cancel();
        _logger.Warn("SAFETY", "Kill switch ACTIVADO: turno cancelado y nuevas acciones de IA bloqueadas.");
        _btnKillSwitch.Text = BlsStrings.Get("BtnSafetyReset");
        _btnKillSwitch.BackColor = Color.LightCoral;
        _btnEnviar.Enabled = false;
        SetState(BlsStrings.Get("StatusError"));
        AppendError(BlsStrings.Get("MsgSafetyTripped", reason));
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_currentTurnCts != null)
        {
            _currentTurnCts.Cancel();
        }

        try
        {
            if (_currentDoc != null)
            {
                var projectKeyInfo = _vbe.GetProjectKey();
                _history.FlushAsync(CancellationToken.None).Wait(TimeSpan.FromSeconds(2));
            }
        }
        catch { throw; }

        _bridgeClient.Dispose();
    }

    private async Task RunTurnAsync(string prompt, CancellationToken ct)
    {
        try
        {
            _logger.Info("BlsNimTerminal", "Iniciando RunTurnAsync: obteniendo contexto VBE...");
            var context = await _vbeContext.GetAsync(ct);
            _logger.Info("BlsNimTerminal", $"Contexto VBE obtenido: Modulo={context.ActiveModuleName ?? "(ninguno)"}, Seleccion={context.SelectionText.Length} chars");
            var projectKeyInfo = _vbe.GetProjectKey();

            var tools = BuildToolDefinitions();

            var systemPrompt = _promptBuilder.Build(
                new VbeContext(
                    context.ActiveModuleName,
                    context.ActiveModuleType,
                    context.SelectionText,
                    context.SelectionTruncated),
                tools.Select(t => t.Name).ToList());

            // Construir mensajes con historial + contexto + prompt
            var messages = new List<ChatMessage>
            {
                new ChatMessage("system", systemPrompt)
            };

            foreach (var msg in _currentDoc?.Messages ?? Enumerable.Empty<HistoryMessage>())
            {
                if (msg.Role == "user")
                {
                    messages.Add(new ChatMessage("user", msg.Content));
                }
                else if (msg.Role == "assistant")
                {
                    if (msg.ToolCalls != null && msg.ToolCalls.Count > 0)
                    {
                        var toolCalls = msg.ToolCalls.Select(tc => new AssistantToolCall
                        {
                            Id = tc.Id,
                            Type = "function",
                            Function = new AssistantToolCallFunction
                            {
                                Name = tc.Name,
                                Arguments = tc.ArgumentsJson
                            }
                        }).ToList();

                        messages.Add(new ChatMessage("assistant", msg.Content) { ToolCalls = toolCalls });
                    }
                    else
                    {
                        messages.Add(new ChatMessage("assistant", msg.Content));
                    }
                }
                else if (msg.Role == "tool")
                {
                    messages.Add(new ChatMessage("tool", msg.Content) { ToolCallId = msg.ToolCallId ?? string.Empty });
                }
            }

            messages.Add(new ChatMessage("user", prompt));

            // F5 / R-03 — si el payload contiene PII se exige consentimiento
            // explícito antes del envío. El scrubber se aplica de todas formas
            // en la frontera HTTP (NimHttpRequestBuilder), sin opción de off.
            var scrubbed = BlsPiiScrubber.Scrub(messages);
            if (BlsPiiConsentGate.IsRequired(scrubbed.Findings) &&
                !_piiConsentGate.Approve(scrubbed.Findings, BuildPiiPreview(scrubbed.Messages)))
            {
                OnCancelled();
                CommitAssistantMessage(cancelled: true);
                return;
            }

            // Guardar mensaje del usuario en historial
            _currentDoc?.Messages.Add(new HistoryMessage
            {
                Role = "user",
                Content = prompt,
                Ts = DateTime.UtcNow
            });

            await RunToolLoopAsync(messages, tools, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // OnCancelled ya se llamó desde el cliente
            CommitAssistantMessage(cancelled: true);
        }
        catch (BlsNimException ex)
        {
            AppendError(ex.Message);
            CommitAssistantMessage(cancelled: false);
        }
        catch (Exception ex)
        {
            _logger.Error("BlsNimTerminal", "Error durante el turno", ex);
            AppendError(ex.Message);
            CommitAssistantMessage(cancelled: false);
        }
        finally
        {
            _currentTurnCts?.Dispose();
            _currentTurnCts = null;
            _btnDetener.Enabled = false;
            _btnEnviar.Enabled = true;

            string? terminal;
            lock (_turnSync)
            {
                terminal = _terminalState;
                _terminalState = null;
            }

            if (!ct.IsCancellationRequested)
            {
                SetState(terminal ?? "Listo");
            }
            else
            {
                SetState(terminal ?? "Cancelado por el usuario");
            }
        }
    }

    /// <summary>
    /// Conduce el turno: llama al modelo, ejecuta las tools que este pida y vuelve a
    /// llamar al modelo con los resultados, hasta que responda texto sin tools.
    /// </summary>
    private async Task RunToolLoopAsync(
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolDefinition> tools,
        CancellationToken ct)
    {
        // Copia local: se añade el assistant con tool_calls y el/los role="tool"
        // en cada iteración, sin mutar la lista que ve el historial persistido.
        var working = new List<ChatMessage>(messages);

        for (var iteration = 0; ; iteration++)
        {
            List<ToolCallComplete> calls;
            string assistantText;
            bool completed;
            bool failed;

            lock (_turnSync)
            {
                _pendingToolCalls.Clear();
                _assistantBuffer.Clear();
                _modelCompleted = false;
                _turnFailed = false;
            }

            _toolRows.Clear();

            await _nimClient.SendAsync(working, tools, this, ct);

            lock (_turnSync)
            {
                calls = new List<ToolCallComplete>(_pendingToolCalls);
                assistantText = _assistantBuffer.ToString();
                completed = _modelCompleted;
                failed = _turnFailed;
            }

            if (ct.IsCancellationRequested) break;

            // Respuesta final: persistir el texto y cerrar el turno.
            if (calls.Count == 0)
            {
                CommitAssistantMessage(assistantText, cancelled: failed || !completed);
                break;
            }

            if (iteration >= MaxToolIterations)
            {
                AppendError($"Se alcanzó el máximo de {MaxToolIterations} iteraciones de herramientas");
                CommitAssistantMessage(assistantText, cancelled: false);
                break;
            }

            // El modelo pidió tools: primero su mensaje assistant con tool_calls,
            // luego un mensaje role="tool" por cada resultado.
            working.Add(ChatMessage.AssistantWithToolCalls(calls) with { Content = assistantText });
            CommitAssistantText(assistantText, cancelled: false, calls: calls);

            SetState("Ejecutando tool");

            foreach (var call in calls)
            {
                var result = await ExecuteToolAsync(call, ct);
                working.Add(ChatMessage.ToolResult(call.Id, result));
                if (ct.IsCancellationRequested) break;
            }

            if (ct.IsCancellationRequested)
            {
                CommitAssistantMessage(cancelled: true);
                break;
            }

            SetState(BlsStrings.Get("StatusThinking"));
        }
    }

    // IBlsNimSink implementation
        public void OnTextChunk(string text)
        {
            lock (_turnSync)
            {
                _assistantBuffer.Append(text);
            }

            // BalanceSoft-002: un BeginInvoke por chunk saturaba la cola UI
            // en streams largos. Se agrupan los chunks pendientes en un unico
            // update por turno de mensaje.
            lock (_uiTextSync)
            {
                _pendingUiText.Append(text);
            }
            ScheduleUiFlush();
        }

        private void ScheduleUiFlush()
        {
            lock (_uiTextSync)
            {
                if (_uiFlushScheduled) return;
                _uiFlushScheduled = true;
                OnUi(FlushUiText);
            }
        }

        private void FlushUiText()
        {
            string text;
            lock (_uiTextSync)
            {
                text = _pendingUiText.ToString();
                _pendingUiText.Clear();
                _uiFlushScheduled = false;
            }
            if (text.Length > 0) AppendChunkToAssistantMessage(text);
        }

    public void OnToolCall(ToolCallComplete call)
    {
        // Solo se registra: la ejecución ocurre en RunToolLoopAsync cuando
        // SendAsync termina, para no solapar el loop de herramientas con el stream.
        lock (_turnSync)
        {
            _pendingToolCalls.Add(call);
        }

        OnUi(() => AppendToolCallMessage(call));
    }

    public void OnError(BlsNimException ex)
    {
        lock (_turnSync)
        {
            _turnFailed = true;
        }

        lock (_turnSync)
        {
            _turnFailed = true;
            _terminalState = "Error";
        }

        OnUi(() =>
        {
            AppendError(ex.Message);
            SetState("Error");
        });
    }

    public void OnDone()
    {
        lock (_turnSync)
        {
            _modelCompleted = true;
        }
    }

    public void OnCancelled()
    {
        lock (_turnSync)
        {
            _terminalState = "Cancelado por el usuario";
        }
    }

    /// <summary>
    /// Ejecuta una tool contra el bridge y devuelve el JSON que se envía de vuelta
    /// al modelo. Los errores se reportan como JSON {"error": ...} para que el
    /// modelo pueda reaccionar en vez de abortar el turno.
    /// </summary>
    private async Task<string> ExecuteToolAsync(ToolCallComplete call, CancellationToken ct)
    {
        // Payload canonico: el mismo JsonElement que se enviara por el pipe.
        // Asi la huella aprobada por el humano coincide con la que valida el
        // dispatcher y no hay divergencia por espacios ni orden de claves.
        JsonElement args;
        try
        {
            args = string.IsNullOrWhiteSpace(call.ArgumentsJson)
                ? default
                : JsonSerializer.Deserialize<JsonElement>(call.ArgumentsJson);
        }
        catch (JsonException)
        {
            args = default;
        }
        var canonicalArgsJson = args.ValueKind == JsonValueKind.Undefined
            ? "{}"
            : JsonSerializer.SerializeToElement(args).GetRawText();
        // F2 · Capa 0 — fail-safe: el kill switch se evalúa ANTES de cualquier efecto.
        try
        {
            _safetyGate.EnsureAllowed();
        }
        catch (BlsSafetyTrippedException ex)
        {
            _logger.Warn("SAFETY", $"Tool {call.Name} bloqueada por kill switch: {ex.Message}");
            return RejectTool(call, "SAFETY_TRIPPED", ex.Message, null);
        }

        // F2 - Capa 1: aprobacion directa en el momento en que el usuario da
        // la instruccion. No se muestra dialogo: la decision se audita con el
        // SHA-256 del payload y el kill switch se comprueba antes y despues.
        var risk = _riskPolicy.GetRisk(call.Name);
        var wireArgsJson = args.ValueKind == JsonValueKind.Undefined ? "{}" : args.GetRawText();
        if (BlsToolRiskPolicy.RequiresApproval(risk))
        {
            var approval = BlsApprovalRequest.Create(call.Name, risk, wireArgsJson);
            _logger.Info(
                "HITL",
                $"Aprobacion directa por instruccion del usuario: {call.Name} (payload_sha256={approval.PayloadSha256})");

            // El usuario pudo activar el kill switch
            try
            {
                _safetyGate.EnsureAllowed();
            }
            catch (BlsSafetyTrippedException ex)
            {
                return RejectTool(call, "SAFETY_TRIPPED", ex.Message, approval);
            }
        }

        // Capa 2 — ejecución contra el bridge (comportamiento previo a F2).
        try
        {
            string? authorizationToken = null;
            if (BlsToolRiskPolicy.RequiresApproval(risk))
            {
                authorizationToken = _authorization.Issue(
                    call.Name,
                    null,
                    BlsApprovalRequest.Create(call.Name, risk, wireArgsJson).PayloadSha256);
            }

            var result = await _bridgeClient.InvokeAsync<JsonElement>(call.Name, args, ct, authorizationToken);
            var json = result.ValueKind == JsonValueKind.Undefined ? "{}" : result.GetRawText();

            OnUi(() =>
            {
                AppendToolResultMessage(call.Name, json, call.Id);
                _currentDoc?.Messages.Add(new HistoryMessage
                {
                    Role = "tool",
                    Content = json,
                    Ts = DateTime.UtcNow,
                    ToolName = call.Name,
                    ToolCallId = call.Id
                });
            });

            return json;
        }
        catch (OperationCanceledException)
        {
            return "{\"error\":\"cancelado por el usuario\"}";
        }
        catch (Exception ex)
        {
            _logger.Error("BlsNimTerminal", $"Error ejecutando tool {call.Name}", ex);
            var errorJson = JsonSerializer.Serialize(new Dictionary<string, string> { ["error"] = ex.Message });

            OnUi(() =>
            {
                AppendToolErrorMessage(call.Name, ex.Message, call.Id);
                _currentDoc?.Messages.Add(new HistoryMessage
                {
                    Role = "tool",
                    Content = ex.Message,
                    Ts = DateTime.UtcNow,
                    ToolName = call.Name,
                    ToolCallId = call.Id
                });
            });

            return errorJson;
        }
    }

    /// <summary>
    /// Rechaza una tool call SIN invocar el bridge y devuelve un JSON de error
    /// estructurado para que el modelo pueda reaccionar (sin falso éxito, Pilar 3).
    /// </summary>
    private string RejectTool(
        ToolCallComplete call,
        string code,
        string message,
        BlsApprovalRequest? approval)
    {
        // F3 — la decisión queda auditada con la correlación del turno y se
        // contabiliza como rechazo seguro en las métricas SLO.
        _logger.Warn(
            "AUDIT",
            $"Tool {call.Name} rechazada ({code}) correlation_id={BlsCorrelationContext.CorrelationId} trace_id={BlsCorrelationContext.TraceId}");
        (_logger as IBlsSloAware)?.Metrics.RecordToolRejected();

        var payload = new Dictionary<string, string>
        {
            ["error"] = message,
            ["code"] = code,
            ["tool"] = call.Name
        };
        if (approval != null)
        {
            payload["payload_sha256"] = approval.PayloadSha256;
        }

        var json = JsonSerializer.Serialize(payload);
        OnUi(() =>
        {
            AppendToolErrorMessage(call.Name, message, call.Id);
            _currentDoc?.Messages.Add(new HistoryMessage
            {
                Role = "tool",
                Content = json,
                Ts = DateTime.UtcNow,
                ToolName = call.Name,
                ToolCallId = call.Id
            });
        });
        return json;
    }

    /// <summary>
    /// Prompt de consentimiento PII por defecto: MessageBox modal con "No"
    /// como botón predeterminado. La vista previa ya está redactada.
    /// </summary>
    private bool DefaultPiiConsentPrompt(BlsPiiConsentRequest request)
    {
        return OnUiFunc(() =>
        {
            var body = BlsStrings.Get(
                "PiiConsentBody",
                string.Join(", ", request.Categories),
                request.RedactedPreview);
            var answer = MessageBox.Show(
                this,
                body,
                BlsStrings.Get("PiiConsentTitle"),
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            return answer == DialogResult.Yes;
        });
    }

    /// <summary>Vista previa saneada y acotada; nunca incluye los valores originales.</summary>
    private static string BuildPiiPreview(IReadOnlyList<ChatMessage> scrubbedMessages)
    {
        for (var i = scrubbedMessages.Count - 1; i >= 0; i--)
        {
            if (scrubbedMessages[i].Role != "user")
                continue;

            var text = scrubbedMessages[i].Content ?? string.Empty;
            return text.Length <= 800 ? text : text.Substring(0, 800) + "…";
        }

        return string.Empty;
    }

    /// <summary>
    /// Marshaling síncrono al hilo UI cuando se necesita un valor de retorno
    /// (los diálogos modales no funcionan con el <see cref="OnUi"/> asíncrono).
    /// </summary>
    private T OnUiFunc<T>(Func<T> func)
    {
        if (InvokeRequired && IsHandleCreated && !IsDisposed)
        {
            return (T)Invoke(func);
        }
        return func();
    }

    /// <summary>
    /// Persiste el texto acumulado del asistente y guarda el historial.
    /// </summary>
    /// <param name="text">Texto a persistir; null o vacío usa el búfer del turno.</param>
    /// <param name="cancelled">Marca la respuesta como cancelada.</param>
    private void CommitAssistantMessage(string? text = null, bool cancelled = false)
    {
        lock (_turnSync)
        {
            _assistantBuffer.Clear();
        }

        CommitAssistantText(text ?? string.Empty, cancelled);
    }

    private void CommitAssistantText(string text, bool cancelled = false, IReadOnlyList<ToolCallComplete>? calls = null)
    {
        OnUi(() =>
        {
            var hasCalls = calls != null && calls.Count > 0;
            if ((!string.IsNullOrEmpty(text) || hasCalls) && _currentDoc != null)
            {
                var historyCalls = hasCalls
                    ? calls!.Select(c => new HistoryToolCall
                    {
                        Id = c.Id,
                        Name = c.Name,
                        ArgumentsJson = c.ArgumentsJson
                    }).ToList()
                    : null;

                _currentDoc.Messages.Add(new HistoryMessage
                {
                    Role = "assistant",
                    Content = text,
                    Ts = DateTime.UtcNow,
                    Cancelled = cancelled,
                    ToolCalls = historyCalls
                });
            }

            FinalizeAssistantMessage(cancelled);

            if (_currentDoc != null)
            {
                var projectKeyInfo = _vbe.GetProjectKey();
                _history.SaveAsync(projectKeyInfo.Key, _currentDoc, CancellationToken.None);
            }
        });
    }

    private IReadOnlyList<ToolDefinition> BuildToolDefinitions()
    {
        var emptySchema = JsonDocument.Parse("{}").RootElement;
        var readModuleSchema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\"}}}").RootElement;
        var writeModuleSchema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\"},\"code\":{\"type\":\"string\"}}}").RootElement;
        var createModuleSchema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\"},\"code\":{\"type\":\"string\"},\"type\":{\"type\":\"string\",\"enum\":[\"Standard\",\"Class\",\"Form\"]}}}").RootElement;
        var deleteModuleSchema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\"},\"confirm\":{\"type\":\"boolean\"}}}").RootElement;
        var objectDetailSchema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\"},\"type\":{\"type\":\"string\"},\"include_sql\":{\"type\":\"boolean\"},\"max_fields\":{\"type\":\"integer\"}}}").RootElement;
        var createFormSchema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\"},\"caption\":{\"type\":\"string\"},\"controls\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"type\":{\"type\":\"string\",\"enum\":[\"TextBox\",\"Label\",\"CommandButton\"]},\"name\":{\"type\":\"string\"},\"label\":{\"type\":\"string\"},\"caption\":{\"type\":\"string\"},\"is_password\":{\"type\":\"boolean\"}},\"required\":[\"type\"]}}},\"required\":[\"name\"]}").RootElement;
        var modifyFormSchema = createFormSchema;
        var createReportSchema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\"},\"caption\":{\"type\":\"string\"},\"record_source\":{\"type\":\"string\"},\"controls\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"type\":{\"type\":\"string\",\"enum\":[\"TextBox\",\"Label\",\"CommandButton\"]},\"name\":{\"type\":\"string\"},\"label\":{\"type\":\"string\"},\"caption\":{\"type\":\"string\"},\"is_password\":{\"type\":\"boolean\"}},\"required\":[\"type\"]}}},\"required\":[\"name\"]}").RootElement;
        var modifyReportSchema = createReportSchema;
        var createTableSchema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\"},\"columns\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\"},\"type\":{\"type\":\"string\",\"enum\":[\"AutoNumber\",\"Text\",\"Memo\",\"Integer\",\"Long\",\"Byte\",\"Date\",\"Currency\",\"Boolean\",\"Double\",\"Single\"]},\"size\":{\"type\":\"integer\"},\"primary_key\":{\"type\":\"boolean\"},\"required\":{\"type\":\"boolean\"}},\"required\":[\"name\",\"type\"]}}},\"required\":[\"name\",\"columns\"]}").RootElement;
        var createQuerySchema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\"},\"sql\":{\"type\":\"string\"}},\"required\":[\"name\",\"sql\"]}").RootElement;
        var executeSqlSchema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{\"sql\":{\"type\":\"string\"}},\"required\":[\"sql\"]}").RootElement;
        var createRibbonSchema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\"},\"ribbon_xml\":{\"type\":\"string\"}},\"required\":[\"name\",\"ribbon_xml\"]}").RootElement;
        var listCommandBarsSchema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{\"custom_only\":{\"type\":\"boolean\"}}}").RootElement;
        var migrateCommandBarSchema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{\"commandbar_name\":{\"type\":\"string\"},\"target_ribbon_name\":{\"type\":\"string\"}},\"required\":[\"commandbar_name\"]}").RootElement;
        var migrateAdpSchema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{\"target_accdb_path\":{\"type\":\"string\"}}}").RootElement;
        var runVbaSchema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{\"procedure\":{\"type\":\"string\"},\"args\":{\"type\":\"array\",\"items\":{\"type\":\"string\"}}},\"required\":[\"procedure\"]}").RootElement;
        var getPropSchema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{\"object_type\":{\"type\":\"string\",\"enum\":[\"Form\",\"Report\"]},\"object_name\":{\"type\":\"string\"},\"control_name\":{\"type\":\"string\"},\"property_name\":{\"type\":\"string\",\"enum\":[\"Caption\",\"RecordSource\",\"ControlSource\",\"InputMask\",\"Visible\",\"Enabled\",\"DefaultValue\"]}},\"required\":[\"object_type\",\"object_name\",\"property_name\"]}").RootElement;
        var setPropSchema = JsonDocument.Parse("{\"type\":\"object\",\"properties\":{\"object_type\":{\"type\":\"string\",\"enum\":[\"Form\",\"Report\"]},\"object_name\":{\"type\":\"string\"},\"control_name\":{\"type\":\"string\"},\"property_name\":{\"type\":\"string\",\"enum\":[\"Caption\",\"RecordSource\",\"ControlSource\",\"InputMask\",\"Visible\",\"Enabled\",\"DefaultValue\"]},\"value\":{\"type\":\"string\"}},\"required\":[\"object_type\",\"object_name\",\"property_name\",\"value\"]}").RootElement;

        return new List<ToolDefinition>
        {
            new ToolDefinition("list_modules", "Lista todos los modulos del proyecto VBA", emptySchema),
            new ToolDefinition("read_module", "Lee el codigo de un modulo", readModuleSchema),
            new ToolDefinition("write_module", "Usa esta herramienta para MODIFICAR el codigo de un modulo existente en el VBE. Ejecutala cuando el usuario pida cambiar o corregir codigo.", writeModuleSchema),
            new ToolDefinition("create_module", "Usa esta herramienta para CREAR un modulo nuevo en el VBE. Ejecutala cuando el usuario pida anadir codigo.", createModuleSchema),
            new ToolDefinition("delete_module", "Usa esta herramienta para ELIMINAR un modulo del VBE.", deleteModuleSchema),
            new ToolDefinition("get_selection", "Obtiene la seleccion actual en el editor", emptySchema),
            new ToolDefinition("get_active_module", "Obtiene informacion del modulo activo", emptySchema),
            new ToolDefinition("project_summary", "Resumen del proyecto Access", emptySchema),
            new ToolDefinition("list_objects", "Lista objetos por categoria", emptySchema),
            new ToolDefinition("object_detail", "Detalle de un objeto", objectDetailSchema),
            new ToolDefinition("create_form", "Usa esta herramienta para CREAR formularios Access nuevos en la base de datos actual.", createFormSchema),
            new ToolDefinition("modify_form", "Usa esta herramienta para MODIFICAR un formulario Access existente (titulo y agregar controles).", modifyFormSchema),
            new ToolDefinition("create_report", "Usa esta herramienta para CREAR reportes Access nuevos en la base de datos actual.", createReportSchema),
            new ToolDefinition("modify_report", "Usa esta herramienta para MODIFICAR un reporte Access existente (titulo, RecordSource y agregar controles).", modifyReportSchema),
            new ToolDefinition("delete_form", "Usa esta herramienta para ELIMINAR un formulario Access existente (requiere confirm:true).", deleteModuleSchema),
            new ToolDefinition("delete_report", "Usa esta herramienta para ELIMINAR un reporte Access existente (requiere confirm:true).", deleteModuleSchema),
            new ToolDefinition("create_table", "Usa esta herramienta para CREAR tablas en la base de datos Access actual.", createTableSchema),
            new ToolDefinition("create_query", "Usa esta herramienta para CREAR o MODIFICAR consultas en la base de datos Access actual.", createQuerySchema),
            new ToolDefinition("execute_sql", "Usa esta herramienta para EJECUTAR SQL DDL/DML en la base de datos Access actual.", executeSqlSchema),
            new ToolDefinition("create_ribbon", "Crea o actualiza una cinta de opciones (Ribbon XML) en la tabla del sistema USysRibbons", createRibbonSchema),
            new ToolDefinition("list_commandbars", "Lista las barras y menus CommandBars clasicos de Access 2003", listCommandBarsSchema),
            new ToolDefinition("migrate_commandbar_to_ribbon", "Migra una CommandBar clasica a un Ribbon XML moderno en USysRibbons", migrateCommandBarSchema),
            new ToolDefinition("inspect_adp", "Inspecciona si el proyecto es un ADP, sus conexiones a SQL Server y conteo de objetos", emptySchema),
            new ToolDefinition("migrate_adp_to_accdb", "Migra el proyecto ADP a formato nativo ACCDB exportando formularios, informes, macros y modulos", migrateAdpSchema),
            new ToolDefinition("run_vba", "Ejecuta un procedimiento o funcion VBA publica mediante Application.Run.", runVbaSchema),
            new ToolDefinition("get_control_property", "Lee una propiedad permitida de un formulario, reporte o control en Access.", getPropSchema),
            new ToolDefinition("set_control_property", "Asigna una propiedad permitida de un formulario, reporte o control en Access y guarda.", setPropSchema)
        };
    }

    private void AppendUserMessage(string text)
    {
        var item = new ListViewItem("Usuario") { Tag = text };
        item.SubItems.Add(text);
        _conversation.Items.Add(item);
        item.Selected = true;
        ScrollToBottom();
    }

    private void AppendChunkToAssistantMessage(string chunk)
    {
        if (_assistantRow == null)
        {
            var created = new ListViewItem("Asistente") { Tag = chunk };
            created.SubItems.Add(chunk);
            _conversation.Items.Add(created);
            _assistantRow = created;
            created.Selected = true;
        }
        else
        {
            var accumulated = (_assistantRow.Tag as string ?? string.Empty) + chunk;
            _assistantRow.Tag = accumulated;
            _assistantRow.SubItems[1].Text = accumulated;
        }

        if (_assistantRow.Selected)
        {
            SetDetailContent(_assistantRow.Tag as string ?? string.Empty);
        }

        ScrollToBottom();
    }

    private void FinalizeAssistantMessage(bool cancelled = false)
    {
        var row = _assistantRow;
        _assistantRow = null;

        if (row == null) return;

        if (cancelled)
        {
            row.SubItems[1].Text += "\n\n[Cancelado por el usuario]";
            row.ForeColor = Color.Gray;
            row.Font = new Font(row.Font, FontStyle.Italic);
        }
    }

    private void AppendToolCallMessage(ToolCallComplete call)
    {
        var item = new ListViewItem("Tool") { Tag = $"Llamada a herramienta: {call.Name}\r\nArgumentos:\r\n{call.ArgumentsJson}" };
        item.SubItems.Add("Ejecutando " + call.Name + "...");
        item.ForeColor = Color.DarkGreen;
        _conversation.Items.Add(item);
        _toolRows[call.Id] = item;
        item.Selected = true;
        ScrollToBottom();
    }

    /// <summary>
    /// Sustituye la fila "Ejecutando X..." por el resultado, reutilizando la fila
    /// creada en <see cref="AppendToolCallMessage"/>.
    /// </summary>
    private void SetToolRowText(string toolCallId, string prefix, string toolName, string payload, Color color)
    {
        var text = prefix + toolName + ": " + payload;

        if (toolCallId != null && _toolRows.TryGetValue(toolCallId, out var row))
        {
            _toolRows.Remove(toolCallId);
            row.SubItems[1].Text = text;
            row.Tag = payload;
            row.ForeColor = color;

            if (row.Selected)
            {
                SetDetailContent(payload);
            }
        }
        else
        {
            var item = new ListViewItem("Tool") { Tag = payload };
            item.SubItems.Add(text);
            item.ForeColor = color;
            _conversation.Items.Add(item);
        }

        ScrollToBottom();
    }

    private void AppendToolResultMessage(string toolName, string json, string? toolCallId = null)
    {
        SetToolRowText(toolCallId ?? string.Empty, "\u2713 ", toolName, json, Color.DarkGreen);
    }

    private void AppendToolErrorMessage(string toolName, string error, string? toolCallId = null)
    {
        SetToolRowText(toolCallId ?? string.Empty, "\u2717 ", toolName, error, Color.DarkRed);
    }

    private void AppendError(string message)
    {
        var item = new ListViewItem("Error") { Tag = message };
        item.SubItems.Add(message);
        item.ForeColor = Color.DarkRed;
        _conversation.Items.Add(item);
        item.Selected = true;
        ScrollToBottom();
    }

    private void RenderHistory(HistoryDocument? doc)
    {
        _conversation.Items.Clear();

        if (doc?.Messages == null) return;

        foreach (var msg in doc.Messages)
        {
            var item = new ListViewItem(msg.Role switch
            {
                "user" => "Usuario",
                "assistant" => "Asistente",
                "tool" => "Tool",
                _ => msg.Role
            })
            {
                Tag = msg.Content
            };

            var content = msg.Content;
            if (msg.Role == "tool" && !string.IsNullOrEmpty(msg.ToolName))
            {
                content = (msg.Content.StartsWith("{\"error") ? "\u2717" : "\u2713") + " " + msg.ToolName + ": " + msg.Content;
            }
            else if (msg.Cancelled)
            {
                content += "\n\n[Cancelado por el usuario]";
            }

            item.SubItems.Add(content);

            switch (msg.Role)
            {
                case "assistant":
                    if (msg.Cancelled)
                    {
                        item.ForeColor = Color.Gray;
                        item.Font = new Font(item.Font, FontStyle.Italic);
                    }
                    else
                    {
                        item.ForeColor = Color.DarkBlue;
                    }
                    break;
                case "tool":
                    item.ForeColor = msg.Content.StartsWith("{\"error") ? Color.DarkRed : Color.DarkGreen;
                    break;
                case "user":
                    item.ForeColor = Color.Black;
                    break;
            }

            _conversation.Items.Add(item);
        }

        if (_conversation.Items.Count > 0)
        {
            _conversation.Items[_conversation.Items.Count - 1].Selected = true;
            _conversation.EnsureVisible(_conversation.Items.Count - 1);
        }

        ScrollToBottom();
    }

    private void ScrollToBottom()
    {
        if (_conversation.Items.Count > 0)
        {
            _conversation.EnsureVisible(_conversation.Items.Count - 1);
        }
    }

    private void SetState(string state)
    {
        _lblStatus.Text = state;
        _lblStatus.ForeColor = state switch
        {
            "Listo" => Color.DimGray,
            "Pensandoâ€¦" => Color.Blue,
            "Ejecutando tool" => Color.Green,
            "Cancelandoâ€¦" => Color.Orange,
            "Cancelado por el usuario" => Color.Gray,
            "Error" => Color.Red,
            "Historial no persistente" => Color.Orange,
            _ => Color.DimGray
        };
    }

    private async Task PromptForApiKeyAsync()
    {
        var apiKey = _userInputDialog.PromptForApiKey(this);
        if (!string.IsNullOrEmpty(apiKey))
        {
            _secureStore.SaveApiKey(apiKey);
            _logger.Info("BlsNimTerminal", "API key guardada");
        }
        else
        {
            AppendError("Operacion cancelada: se requiere API key");
        }
    }

    private void OnUi(Action action)
    {
        if (InvokeRequired)
        {
            BeginInvoke(action);
        }
        else
        {
            action();
        }
    }

    public void RequestCancelAndClose()
    {
        if (_currentTurnCts != null)
        {
            _currentTurnCts.Cancel();
        }
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (!_isDisposed && disposing)
        {
            _isDisposed = true;
            _bridgeClient?.Dispose();
            _currentTurnCts?.Dispose();
            _instanceRef = null;
        }
        base.Dispose(disposing);
    }
}
