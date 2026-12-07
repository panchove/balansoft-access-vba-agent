// Copyright © 2026 Balansoft
// SPDX-License-Identifier: LGPL-3.0-or-later

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Balansoft.AIAddin.Helpers;
using Balansoft.AIAddin.AccessIntegration;
using Balansoft.AIAddin.UI;
using Balansoft.AIAddin.VbeIntegration;

namespace Balansoft.AIAddin.Core.Protocol;

/// <summary>
/// Despacha solicitudes JSON-RPC a los handlers correspondientes.
/// Valida whitelist, parámetros y mapea excepciones a códigos de error.
/// </summary>
public sealed class JsonRpcDispatcher
{
    private static readonly BlsToolRiskPolicy RiskPolicy = new BlsToolRiskPolicy();

    private readonly IBlsVbe _vbe;
    private readonly IBlsAccess _access;
    private readonly IUiScheduler _ui;
    private readonly IBlsLogger _logger;
    private readonly IBlsIdempotencyCache _idempotency;
    private readonly BlsToolAuthorizationRegistry? _authorization;
    private readonly BlsSafetyGate? _safetyGate;
    private readonly int _maxToolIterations;
    private readonly SemaphoreSlim _vbeGate = new(1, 1);
    private readonly ConcurrentDictionary<string, TurnCounter> _turnCounters = new(StringComparer.Ordinal);

    private sealed class TurnCounter
    {
        private int _count;
        public int Increment() => System.Threading.Interlocked.Increment(ref _count);
    }

    /// <summary>Constructor heredado: solo para tests; no refuerza HITL en el bridge.</summary>
    internal JsonRpcDispatcher(
        IBlsVbe vbe,
        IBlsAccess access,
        IUiScheduler ui,
        IBlsLogger logger)
        : this(vbe, access, ui, logger, new BlsIdempotencyCache())
    {
    }

    /// <summary>Constructor F4: permite inyectar la caché (reloj y TTL) en tests.</summary>
    internal JsonRpcDispatcher(
        IBlsVbe vbe,
        IBlsAccess access,
        IUiScheduler ui,
        IBlsLogger logger,
        IBlsIdempotencyCache idempotency)
        : this(vbe, access, ui, logger, idempotency, null, null, 32, false)
    {
    }

    /// <summary>
    /// Constructor de producción: refuerza fail-safe, HITL y el tope de
    /// iteraciones en la frontera del pipe (Fase 1, auditoría 2026-11-22).
    /// </summary>
    public JsonRpcDispatcher(
        IBlsVbe vbe,
        IBlsAccess access,
        IUiScheduler ui,
        IBlsLogger logger,
        IBlsIdempotencyCache idempotency,
        BlsToolAuthorizationRegistry authorization,
        BlsSafetyGate safetyGate,
        int? maxToolIterations = null)
        : this(
            vbe, access, ui, logger, idempotency,
            BlsContract.RequiresNotNull(authorization, nameof(authorization)),
            BlsContract.RequiresNotNull(safetyGate, nameof(safetyGate)),
            maxToolIterations ?? BlsSettings.Current.MaxToolIterations,
            true)
    {
    }

    private JsonRpcDispatcher(
        IBlsVbe vbe,
        IBlsAccess access,
        IUiScheduler ui,
        IBlsLogger logger,
        IBlsIdempotencyCache idempotency,
        BlsToolAuthorizationRegistry? authorization,
        BlsSafetyGate? safetyGate,
        int? maxToolIterations,
        bool enforceSafety)
    {
        _vbe = BlsContract.RequiresNotNull(vbe, nameof(vbe));
        _access = BlsContract.RequiresNotNull(access, nameof(access));
        _ui = BlsContract.RequiresNotNull(ui, nameof(ui));
        _logger = BlsContract.RequiresNotNull(logger, nameof(logger));
        _idempotency = BlsContract.RequiresNotNull(idempotency, nameof(idempotency));
        _authorization = enforceSafety ? authorization : null;
        _safetyGate = enforceSafety ? safetyGate : null;
        var effectiveMax = maxToolIterations ?? BlsSettings.Current.MaxToolIterations;
        BlsContract.RequiresRange(effectiveMax > 0, nameof(maxToolIterations));
        _maxToolIterations = effectiveMax;
    }

    /// <summary>
    /// Despacha una solicitud y devuelve la respuesta.
    /// </summary>
    public async Task<JsonRpcResponse> DispatchAsync(JsonRpcRequest request, CancellationToken ct)
    {
        // F3 — restaura la correlación del turno en el hilo del bridge para que
        // TODOS los eventos (incluidos los errores) lleven los mismos IDs.
        using var correlationScope = BlsCorrelationContext.Begin(request.CorrelationId, request.TraceId);
        _logger.Info(
            "JsonRpcDispatcher",
            $"dispatch method={request.Method} correlation_id={correlationScope.CorrelationId} trace_id={correlationScope.TraceId}");

        // Validación JSON-RPC básica
        if (!string.Equals(request.JsonRpc, "2.0", StringComparison.Ordinal))
        {
            return JsonRpcResponse.CreateError(request.Id, new JsonRpcError(
                JsonRpcErrorCodes.InvalidRequest,
                "jsonrpc debe ser '2.0'",
                new JsonRpcErrorData("InvalidRequest", null, null, null)));
        }

        // Whitelist
        if (!JsonRpcMethods.All.Any(m => string.Equals(m, request.Method, StringComparison.Ordinal)))
        {
            return JsonRpcResponse.CreateError(request.Id, new JsonRpcError(
                JsonRpcErrorCodes.MethodNotFound,
                $"Método no encontrado: {request.Method}",
                new JsonRpcErrorData("MethodNotFound", request.Method, null, null)));
        }

        // Fase 1 - fail-safe en la frontera del bridge. La terminal tambien
        // comprueba el kill switch, pero un cliente directo del pipe no pasa
        // por la terminal: la parada determinista debe vivir aqui (IEEE 7009).
        if (_safetyGate != null)
        {
            try
            {
                _safetyGate.EnsureAllowed();
            }
            catch (BlsSafetyTrippedException ex)
            {
                _logger.Warn("SAFETY", $"Tool {request.Method} bloqueada por kill switch en el bridge: {ex.Message}");
                return JsonRpcResponse.CreateError(request.Id, new JsonRpcError(
                    JsonRpcErrorCodes.SafetyTripped,
                    $"SAFETY_TRIPPED: {ex.Message}",
                    new JsonRpcErrorData("SafetyTripped", request.Method, null, null)));
            }
        }

        // F4 - Solo se deduplican escrituras (Medium/High). Las lecturas se
        // ejecutan siempre para no devolver un estado obsoleto del VBE.
        // Fase 4: la clave se deriva en el servidor desde correlation_id,
        // metodo y parametros. No se confia en la clave del cliente (R-06).
        string? idempotencyKey = null;
        if (RiskPolicy.GetRisk(request.Method) != BlsToolRisk.Low)
        {
            var derivedKey = BlsIdempotencyKey.For(request.Method, request.Params, request.CorrelationId);
            if (_idempotency.TryGet(derivedKey, out var cached) && cached != null)
            {
                _logger.Info("JsonRpcDispatcher",
                    $"idempotency hit key={ShortKey(derivedKey)} method={request.Method} correlation_id={correlationScope.CorrelationId}");
                return cached with { Id = request.Id, IdempotentReplay = true };
            }
            idempotencyKey = derivedKey;
        }

        // Fase 1 - HITL en la frontera del pipe. El token solo lo emite la
        // terminal despues de una aprobacion humana real; es de un solo uso
        // y esta ligado al metodo, al turno y al SHA-256 del payload.
        if (_authorization != null && BlsToolRiskPolicy.RequiresApproval(RiskPolicy.GetRisk(request.Method)))
        {
            var payloadJson = request.Params?.GetRawText() ?? "{}";
            var approval = BlsApprovalRequest.Create(request.Method, RiskPolicy.GetRisk(request.Method), payloadJson);
            if (!_authorization.Validate(
                    request.AuthorizationToken,
                    request.Method,
                    null,
                    approval.PayloadSha256))
            {
                _logger.Warn(
                    "HITL",
                    $"Tool {request.Method} denegada en bridge; token={(string.IsNullOrEmpty(request.AuthorizationToken) ? "AUSENTE" : request.AuthorizationToken.Substring(0, 8))} correlation={request.CorrelationId} payload_sha256={approval.PayloadSha256}");
                return JsonRpcResponse.CreateError(request.Id, new JsonRpcError(
                    JsonRpcErrorCodes.HitlDenied,
                    $"HITL_DENIED: accion no autorizada en el bridge",
                    new JsonRpcErrorData("HitlDenied", request.Method, null, null)));
            }
        }

        // Fase 1 - tope de iteraciones por turno, tambien en el servidor.
        if (_authorization != null && !string.IsNullOrWhiteSpace(request.CorrelationId))
        {
            if (_turnCounters.Count > 1024) _turnCounters.Clear();
            var counter = _turnCounters.GetOrAdd(request.CorrelationId!, _ => new TurnCounter());
            if (counter.Increment() > _maxToolIterations)
            {
                _logger.Warn("SAFETY", $"Turno {request.CorrelationId} excede el maximo de {_maxToolIterations} tool calls");
                return JsonRpcResponse.CreateError(request.Id, new JsonRpcError(
                    JsonRpcErrorCodes.ToolIterationLimit,
                    $"Se alcanzo el maximo de {_maxToolIterations} iteraciones de herramientas",
                    new JsonRpcErrorData("ToolIterationLimit", request.Method, null, null)));
            }
        }

        JsonRpcResponse response;
        try
        {
            response = request.Method switch
            {
                JsonRpcMethods.ListModules       => await HandleVbeAsync(request, ct, () => _vbe.ListModules()),
                JsonRpcMethods.ReadModule        => await HandleVbeAsync(request, ct, () => _vbe.ReadModule(GetStringParam(request, "name"))),
                JsonRpcMethods.WriteModule       => await HandleVbeAsync(request, ct, async () => _vbe.WriteModule(GetStringParam(request, "name"), GetStringParam(request, "code"))),
                JsonRpcMethods.CreateModule      => await HandleVbeAsync(request, ct, async () => _vbe.CreateModule(
                    GetStringParam(request, "name"),
                    GetStringParam(request, "code", allowEmpty: true),
                    ParseComponentType(GetStringParam(request, "type")))),
                JsonRpcMethods.DeleteModule      => await HandleVbeAsync(request, ct, async () => _vbe.DeleteModule(
                    GetStringParam(request, "name"),
                    GetBoolParam(request, "confirm"))),
                JsonRpcMethods.GetSelection      => await HandleVbeAsync(request, ct, () => _vbe.GetSelection()),
                JsonRpcMethods.GetActiveModule   => await HandleVbeAsync(request, ct, () => _vbe.GetActiveModule()),
                JsonRpcMethods.ProjectSummary    => await HandleAccessAsync(request, ct, () => _access.ProjectSummary()),
                JsonRpcMethods.ListObjects       => await HandleAccessAsync(request, ct, () => _access.ListObjects()),
                JsonRpcMethods.ObjectDetail      => await HandleAccessAsync(request, ct, () => _access.ObjectDetail(
                    GetStringParam(request, "name"),
                    GetStringParam(request, "type"),
                    GetBoolParam(request, "includeSql", false),
                    GetIntParam(request, "maxFields", 200))),
                JsonRpcMethods.CreateForm        => await HandleAccessAsync(request, ct, () => _access.CreateForm(
                    GetStringParam(request, "name"),
                    GetOptionalStringParam(request, "caption"),
                    GetControlsParam(request, "controls"))),
                JsonRpcMethods.ModifyForm        => await HandleAccessAsync(request, ct, () => _access.ModifyForm(
                    GetStringParam(request, "name"),
                    GetOptionalStringParam(request, "caption"),
                    GetControlsParam(request, "controls"))),
                JsonRpcMethods.CreateReport      => await HandleAccessAsync(request, ct, () => _access.CreateReport(
                    GetStringParam(request, "name"),
                    GetOptionalStringParam(request, "caption"),
                    GetOptionalStringParam(request, "record_source"),
                    GetControlsParam(request, "controls"))),
                JsonRpcMethods.ModifyReport      => await HandleAccessAsync(request, ct, () => _access.ModifyReport(
                    GetStringParam(request, "name"),
                    GetOptionalStringParam(request, "caption"),
                    GetOptionalStringParam(request, "record_source"),
                    GetControlsParam(request, "controls"))),
                JsonRpcMethods.DeleteForm        => await HandleAccessAsync(request, ct, () => _access.DeleteForm(
                    GetStringParam(request, "name"),
                    GetBoolParam(request, "confirm", false))),
                JsonRpcMethods.DeleteReport      => await HandleAccessAsync(request, ct, () => _access.DeleteReport(
                    GetStringParam(request, "name"),
                    GetBoolParam(request, "confirm", false))),
                JsonRpcMethods.RunVba            => await HandleAccessAsync(request, ct, () => _access.RunVba(
                    GetStringParam(request, "procedure"),
                    GetOptionalStringListParam(request, "args"))),
                JsonRpcMethods.GetControlProperty => await HandleAccessAsync(request, ct, () => _access.GetControlProperty(
                    GetStringParam(request, "object_type"),
                    GetStringParam(request, "object_name"),
                    GetOptionalStringParam(request, "control_name"),
                    GetStringParam(request, "property_name"))),
                JsonRpcMethods.SetControlProperty => await HandleAccessAsync(request, ct, () => _access.SetControlProperty(
                    GetStringParam(request, "object_type"),
                    GetStringParam(request, "object_name"),
                    GetOptionalStringParam(request, "control_name"),
                    GetStringParam(request, "property_name"),
                    GetStringParam(request, "value"))),
                JsonRpcMethods.CreateTable       => await HandleAccessAsync(request, ct, () => _access.CreateTable(
                    GetStringParam(request, "name"),
                    GetColumnsParam(request, "columns"))),
                JsonRpcMethods.CreateQuery       => await HandleAccessAsync(request, ct, () => _access.CreateQuery(
                    GetStringParam(request, "name"),
                    GetStringParam(request, "sql"))),
                JsonRpcMethods.ExecuteSql        => await HandleAccessAsync(request, ct, () => _access.ExecuteSql(
                    GetStringParam(request, "sql"))),
                JsonRpcMethods.CreateRibbon      => await HandleAccessAsync(request, ct, () => _access.CreateRibbon(
                    GetStringParam(request, "name"),
                    GetStringParam(request, "ribbon_xml"))),
                JsonRpcMethods.ListCommandBars   => await HandleAccessAsync(request, ct, () => _access.ListCommandBars(
                    GetBoolParam(request, "custom_only", true))),
                JsonRpcMethods.MigrateCommandBarToRibbon => await HandleAccessAsync(request, ct, () => _access.MigrateCommandBarToRibbon(
                    GetStringParam(request, "commandbar_name"),
                    GetOptionalStringParam(request, "target_ribbon_name"))),
                JsonRpcMethods.InspectAdp        => await HandleAccessAsync(request, ct, () => _access.InspectAdp()),
                JsonRpcMethods.MigrateAdpToAccdb => await HandleAccessAsync(request, ct, () => _access.MigrateAdpToAccdb(
                    GetOptionalStringParam(request, "target_accdb_path"))),
                _ => JsonRpcResponse.CreateError(request.Id, new JsonRpcError(
                    JsonRpcErrorCodes.MethodNotFound,
                    $"Método no implementado: {request.Method}",
                    new JsonRpcErrorData("MethodNotFound", request.Method, null, null)))
            };
        }
        catch (BlsInvalidParamsException ex)
        {
            return JsonRpcResponse.CreateError(request.Id, new JsonRpcError(
                JsonRpcErrorCodes.InvalidParams,
                $"InvalidParamsException: {ex.Message}",
                new JsonRpcErrorData("InvalidParamsException", request.Method, null, GetStack())));
        }
        catch (BlsVbeUnavailableException ex)
        {
            return JsonRpcResponse.CreateError(request.Id, new JsonRpcError(
                JsonRpcErrorCodes.ApplicationError,
                $"VbeUnavailableException: {ex.Message}",
                new JsonRpcErrorData("VbeUnavailableException", request.Method, null, GetStack())));
        }
        catch (BlsVbeException ex)
        {
            return JsonRpcResponse.CreateError(request.Id, new JsonRpcError(
                JsonRpcErrorCodes.ApplicationError,
                $"VbeException: {ex.Message}",
                new JsonRpcErrorData("VbeException", request.Method, null, GetStack())));
        }
        catch (BlsAccessException ex)
        {
            return JsonRpcResponse.CreateError(request.Id, new JsonRpcError(
                JsonRpcErrorCodes.ApplicationError,
                $"AccessException: {ex.Message}",
                new JsonRpcErrorData("AccessException", request.Method, null, GetStack())));
        }
        catch (BlsComException ex)
        {
            return JsonRpcResponse.CreateError(request.Id, new JsonRpcError(
                JsonRpcErrorCodes.ApplicationError,
                $"ComException: {ex.Message}",
                new JsonRpcErrorData("ComException", request.Method, ex.HResult.ToString("X8"), GetStack())));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _logger.Info("JsonRpcDispatcher", $"Cancelación de usuario en {request.Method}");
            return JsonRpcResponse.Cancelled(request.Id);
        }
        catch (Exception ex)
        {
            _logger.Error("JsonRpcDispatcher", $"Excepción no controlada en {request.Method}", ex);
            return JsonRpcResponse.CreateError(request.Id, new JsonRpcError(
                JsonRpcErrorCodes.InternalError,
                $"InternalError: {ex.Message}",
                new JsonRpcErrorData("InternalError", request.Method, null, GetStack())));
        }

        // Los errores y las cancelaciones no se cachean: deben poder
        // reintentarse. Solo una escritura completada con éxito es reutilizable.
        if (idempotencyKey != null
            && response.Error == null
            && !ct.IsCancellationRequested)
        {
            _idempotency.Store(idempotencyKey, response with { IdempotentReplay = false });
        }

        return response;
    }

    private static string ShortKey(string key)
    {
        return key.Length <= 8 ? key : key.Substring(0, 8);
    }

    private async Task<JsonRpcResponse> HandleVbeAsync(
        JsonRpcRequest request,
        CancellationToken ct,
        Func<Task> op)
    {
        if (ct.IsCancellationRequested)
            return JsonRpcResponse.Cancelled(request.Id);

        await _vbeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _ui.RunAsync(op).ConfigureAwait(false);
            return JsonRpcResponse.Ok(request.Id);
        }
        finally
        {
            _vbeGate.Release();
        }
    }

    private async Task<JsonRpcResponse> HandleVbeAsync<T>(
        JsonRpcRequest request,
        CancellationToken ct,
        Func<T> op)
    {
        if (ct.IsCancellationRequested)
            return JsonRpcResponse.Cancelled(request.Id);

        await _vbeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var result = await _ui.RunAsync(op).ConfigureAwait(false);
            return JsonRpcResponse.Ok(request.Id, result);
        }
        finally
        {
            _vbeGate.Release();
        }
    }

    private async Task<JsonRpcResponse> HandleAccessAsync(
        JsonRpcRequest request,
        CancellationToken ct,
        Func<Task> op)
    {
        if (ct.IsCancellationRequested)
            return JsonRpcResponse.Cancelled(request.Id);

        await _ui.RunAsync(op).ConfigureAwait(false);
        return JsonRpcResponse.Ok(request.Id);
    }

    private async Task<JsonRpcResponse> HandleAccessAsync<T>(
        JsonRpcRequest request,
        CancellationToken ct,
        Func<T> op)
    {
        if (ct.IsCancellationRequested)
            return JsonRpcResponse.Cancelled(request.Id);

        var result = await _ui.RunAsync(op).ConfigureAwait(false);
        return JsonRpcResponse.Ok(request.Id, result);
    }

    private string GetStringParam(JsonRpcRequest request, string name, bool allowEmpty = false)
    {
        if (!request.Params.HasValue || request.Params.Value.ValueKind == JsonValueKind.Null)
            throw new BlsInvalidParamsException($"Parámetro requerido: {name}");

        var elem = request.Params.Value;
        if (elem.ValueKind != JsonValueKind.Object)
            throw new BlsInvalidParamsException("params debe ser un objeto");

        if (!elem.TryGetProperty(name, out var prop))
            throw new BlsInvalidParamsException($"Parámetro requerido: {name}");

        if (prop.ValueKind != JsonValueKind.String)
            throw new BlsInvalidParamsException($"Parámetro '{name}' debe ser string");

        var value = prop.GetString();
        if (!allowEmpty && string.IsNullOrEmpty(value))
            throw new BlsInvalidParamsException($"Parámetro '{name}' no puede ser vacío");

        return value!;
    }

    private static IReadOnlyList<string>? GetOptionalStringListParam(JsonRpcRequest request, string name)
    {
        if (request.Params is { ValueKind: JsonValueKind.Object } obj &&
            obj.TryGetProperty(name, out var prop) &&
            prop.ValueKind == JsonValueKind.Array)
        {
            var list = new List<string>();
            foreach (var item in prop.EnumerateArray())
            {
                list.Add(item.ToString());
            }
            return list;
        }
        return null;
    }

    private string? GetOptionalStringParam(JsonRpcRequest request, string name)
    {
        if (!request.Params.HasValue || request.Params.Value.ValueKind == JsonValueKind.Null)
            return null;

        var elem = request.Params.Value;
        if (elem.ValueKind != JsonValueKind.Object)
            return null;

        if (!elem.TryGetProperty(name, out var prop))
            return null;

        if (prop.ValueKind == JsonValueKind.Null)
            return null;

        if (prop.ValueKind != JsonValueKind.String)
            throw new BlsInvalidParamsException($"Parámetro '{name}' debe ser string");

        return prop.GetString();
    }

    private IReadOnlyList<CreateFormControl>? GetControlsParam(JsonRpcRequest request, string name)
    {
        if (!request.Params.HasValue || request.Params.Value.ValueKind == JsonValueKind.Null)
            return null;

        var elem = request.Params.Value;
        if (elem.ValueKind != JsonValueKind.Object)
            return null;

        if (!elem.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Array)
            return null;

        var list = new List<CreateFormControl>();
        foreach (var item in prop.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            string type = item.TryGetProperty("type", out var pType) && pType.ValueKind == JsonValueKind.String ? pType.GetString() ?? "" : "";
            string ctrlName = item.TryGetProperty("name", out var pName) && pName.ValueKind == JsonValueKind.String ? pName.GetString() ?? "" : "";
            string? label = item.TryGetProperty("label", out var pLabel) && pLabel.ValueKind == JsonValueKind.String ? pLabel.GetString() : null;
            string? caption = item.TryGetProperty("caption", out var pCaption) && pCaption.ValueKind == JsonValueKind.String ? pCaption.GetString() : null;
            bool isPassword = item.TryGetProperty("is_password", out var pPwd) && (pPwd.ValueKind == JsonValueKind.True || pPwd.ValueKind == JsonValueKind.False) && pPwd.GetBoolean();

            if (!string.IsNullOrWhiteSpace(type))
            {
                list.Add(new CreateFormControl(type, ctrlName, label, caption, isPassword));
            }
        }
        return list;
    }

    private IReadOnlyList<CreateColumnSpec> GetColumnsParam(JsonRpcRequest request, string name)
    {
        if (!request.Params.HasValue || request.Params.Value.ValueKind == JsonValueKind.Null)
            throw new BlsInvalidParamsException($"Parámetro requerido: {name}");

        var elem = request.Params.Value;
        if (elem.ValueKind != JsonValueKind.Object)
            throw new BlsInvalidParamsException("params debe ser un objeto");

        if (!elem.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Array)
            throw new BlsInvalidParamsException($"Parámetro '{name}' debe ser un array de columnas");

        var list = new List<CreateColumnSpec>();
        foreach (var item in prop.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            string colName = item.TryGetProperty("name", out var pName) && pName.ValueKind == JsonValueKind.String ? pName.GetString() ?? "" : "";
            string colType = item.TryGetProperty("type", out var pType) && pType.ValueKind == JsonValueKind.String ? pType.GetString() ?? "" : "";
            int? size = item.TryGetProperty("size", out var pSize) && pSize.ValueKind == JsonValueKind.Number ? pSize.GetInt32() : null;
            bool pk = item.TryGetProperty("primary_key", out var pPk) && (pPk.ValueKind == JsonValueKind.True || pPk.ValueKind == JsonValueKind.False) && pPk.GetBoolean();
            bool req = item.TryGetProperty("required", out var pReq) && (pReq.ValueKind == JsonValueKind.True || pReq.ValueKind == JsonValueKind.False) && pReq.GetBoolean();

            if (string.IsNullOrWhiteSpace(colName) || string.IsNullOrWhiteSpace(colType))
            {
                throw new BlsInvalidParamsException("Cada columna debe especificar 'name' y 'type'");
            }

            list.Add(new CreateColumnSpec(colName, colType, size, pk, req));
        }

        if (list.Count == 0)
        {
            throw new BlsInvalidParamsException($"'{name}' no puede estar vacío");
        }

        return list;
    }

    private bool GetBoolParam(JsonRpcRequest request, string name, bool defaultValue = false)
    {
        if (!request.Params.HasValue || request.Params.Value.ValueKind == JsonValueKind.Null)
            return defaultValue;

        var elem = request.Params.Value;
        if (elem.ValueKind != JsonValueKind.Object)
            throw new BlsInvalidParamsException("params debe ser un objeto");

        if (!elem.TryGetProperty(name, out var prop))
            return defaultValue;

        if (prop.ValueKind != JsonValueKind.True && prop.ValueKind != JsonValueKind.False)
            throw new BlsInvalidParamsException($"Parámetro '{name}' debe ser boolean");

        return prop.GetBoolean();
    }

    private int GetIntParam(JsonRpcRequest request, string name, int defaultValue)
    {
        if (!request.Params.HasValue || request.Params.Value.ValueKind == JsonValueKind.Null)
            return defaultValue;

        var elem = request.Params.Value;
        if (elem.ValueKind != JsonValueKind.Object)
            throw new BlsInvalidParamsException("params debe ser un objeto");

        if (!elem.TryGetProperty(name, out var prop))
            return defaultValue;

        if (prop.ValueKind != JsonValueKind.Number)
            throw new BlsInvalidParamsException($"Parámetro '{name}' debe ser número");

        return prop.GetInt32();
    }

    private VbeComponentType ParseComponentType(string type)
    {
        return type switch
        {
            "Standard" => VbeComponentType.Standard,
            "Class"    => VbeComponentType.Class,
            "Form"     => VbeComponentType.Form,
            _ => throw new BlsInvalidParamsException($"type inválido: {type}. Válidos: Standard, Class, Form")
        };
    }

    private string? GetStack()
    {
#if DEBUG
        return Environment.StackTrace;
#else
        return null;
#endif
    }
}
