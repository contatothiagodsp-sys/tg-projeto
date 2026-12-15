using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;

namespace ThgOptimization.Infrastructure;

/// <summary>
/// Leitura segura de uma linha retornada pelo WMI, válida apenas dentro da função de mapeamento de <see cref="Wmi"/>.
/// Propriedade nula, ausente ou de tipo incompatível vira <see langword="null"/> sem lançar exceção.
/// </summary>
public readonly struct WmiRow
{
    private readonly ManagementBaseObject _obj;

    internal WmiRow(ManagementBaseObject obj) => _obj = obj;

    public object? Raw(string property)
    {
        try { return _obj[property]; }
        catch (Exception ex) when (ex is ManagementException or COMException or KeyNotFoundException or InvalidCastException)
        {
            return null;
        }
    }

    public string? Str(string property) => Raw(property)?.ToString()?.Trim();

    public string? RawStr(string property) => Raw(property)?.ToString();

    public int? Int(string property)
    {
        if (Raw(property) is not { } v) return null;
        try { return Convert.ToInt32(v); }
        catch { return null; }
    }

    public uint? UInt(string property)
    {
        if (Raw(property) is not { } v) return null;
        try { return Convert.ToUInt32(v); }
        catch { return null; }
    }

    public long? Long(string property)
    {
        if (Raw(property) is not { } v) return null;
        try { return Convert.ToInt64(v); }
        catch { return null; }
    }

    public ulong? ULong(string property)
    {
        if (Raw(property) is not { } v) return null;
        try { return Convert.ToUInt64(v); }
        catch { return null; }
    }

    public bool? Bool(string property) => Raw(property) is bool b ? b : null;

    public T? As<T>(string property) where T : class => Raw(property) as T;

    public DateTime? Date(string property) => Wmi.ParseDate(Str(property));

    public Dictionary<string, object?> ToDictionary()
    {
        var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (PropertyData p in _obj.Properties)
                dict[p.Name] = p.Value;
        }
        catch (Exception ex) when (ex is ManagementException or COMException)
        {
            AppLog.Debug("wmi", ex);
        }
        return dict;
    }

    public T? MapObject<T>(string property, Func<WmiRow, T> map)
    {
        if (Raw(property) is not ManagementBaseObject sub) return default;
        using (sub)
            return map(new WmiRow(sub));
    }

    public List<T> MapArray<T>(string property, Func<WmiRow, T> map)
    {
        var list = new List<T>();
        if (Raw(property) is not ManagementBaseObject[] items) return list;
        foreach (var item in items)
        {
            if (item == null) continue;
            using (item)
                list.Add(map(new WmiRow(item)));
        }
        return list;
    }

    public T? Invoke<T>(string area, string methodName, IReadOnlyDictionary<string, object?>? args, Func<WmiRow, T> map,
        TimeSpan? timeout = null, CancellationToken cancellation = default)
    {
        if (_obj is not ManagementObject mo) return default;
        try
        {
            using var lease = Wmi.EnterOperation(timeout, cancellation);
            lease.Token.ThrowIfCancellationRequested();
            ManagementBaseObject? inParams = null;
            if (args is { Count: > 0 })
            {
                inParams = mo.GetMethodParameters(methodName);
                foreach (var kv in args)
                    inParams[kv.Key] = kv.Value;
            }
            using (inParams)
            using (var output = mo.InvokeMethod(methodName, inParams, new InvokeMethodOptions { Timeout = lease.Timeout }))
                return output != null ? map(new WmiRow(output)) : default;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException or TimeoutException or OperationCanceledException or InvalidCastException)
        {
            AppLog.Debug(area, ex);
            return default;
        }
    }
}

/// <summary>
/// Único ponto do Core que instancia objetos de <see cref="System.Management"/>. Garante tempo limite,
/// descarte imediato dos objetos COM retornados, leitura segura de propriedades e captura uniforme de falhas.
/// </summary>
public static class Wmi
{
    public const string DefaultScope = @"root\CIMV2";
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    private const int MaxConcurrentOperations = 4;
    private static readonly SemaphoreSlim Gate = new(MaxConcurrentOperations, MaxConcurrentOperations);
    private static readonly AsyncLocal<BudgetState?> AmbientBudget = new();

    private sealed class BudgetState
    {
        internal BudgetState(TimeSpan budget, CancellationToken token)
        {
            Deadline = Stopwatch.GetTimestamp() + (long)Math.Max(0, budget.TotalSeconds * Stopwatch.Frequency);
            Token = token;
        }

        internal long Deadline { get; }
        internal CancellationToken Token { get; }
    }

    private sealed class BudgetScope : IDisposable
    {
        private readonly BudgetState? _previous;
        private bool _disposed;

        internal BudgetScope(BudgetState? previous) => _previous = previous;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            AmbientBudget.Value = _previous;
        }
    }

    internal sealed class OperationLease : IDisposable
    {
        private readonly CancellationTokenSource _linked;
        private bool _disposed;

        internal OperationLease(CancellationTokenSource linked, CancellationToken token, TimeSpan timeout)
        {
            _linked = linked;
            Token = token;
            Timeout = timeout;
        }

        internal CancellationToken Token { get; }
        internal TimeSpan Timeout { get; }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Gate.Release();
            _linked.Dispose();
        }
    }

    /// <summary>Orçamento e cancelamento válidos para as operações WMI do fluxo assíncrono atual.</summary>
    public static IDisposable UseBudget(TimeSpan budget, CancellationToken cancellationToken = default)
    {
        var previous = AmbientBudget.Value;
        AmbientBudget.Value = new BudgetState(budget, cancellationToken);
        return new BudgetScope(previous);
    }

    public static bool HasBudget => AmbientBudget.Value is not null;
    public static CancellationToken CurrentCancellationToken => AmbientBudget.Value?.Token ?? CancellationToken.None;

    public static TimeSpan? RemainingBudget
    {
        get
        {
            var state = AmbientBudget.Value;
            if (state is null) return null;
            long remaining = state.Deadline - Stopwatch.GetTimestamp();
            if (remaining <= 0) return TimeSpan.Zero;
            return TimeSpan.FromSeconds((double)remaining / Stopwatch.Frequency);
        }
    }

    public static bool BudgetExpired => RemainingBudget is { } remaining && remaining <= TimeSpan.Zero;

    internal static TimeSpan ResolveTimeout(TimeSpan? timeout)
    {
        TimeSpan t = timeout ?? DefaultTimeout;
        if (t <= TimeSpan.Zero) t = TimeSpan.FromMilliseconds(1);
        if (RemainingBudget is { } remaining)
        {
            if (remaining <= TimeSpan.Zero)
                throw new OperationCanceledException("O tempo limite da operação WMI terminou.");
            if (remaining < t) t = remaining;
        }
        return t;
    }

    internal static OperationLease EnterOperation(TimeSpan? timeout, CancellationToken cancellation)
    {
        var ambient = CurrentCancellationToken;
        var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, ambient);
        try
        {
            var token = linked.Token;
            token.ThrowIfCancellationRequested();
            TimeSpan t = ResolveTimeout(timeout);
            if (!Gate.Wait(t, token))
                throw new TimeoutException("O tempo limite para iniciar a operação WMI terminou.");
            return new OperationLease(linked, token, t);
        }
        catch
        {
            linked.Dispose();
            throw;
        }
    }

    private static void EnsureBudget(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (BudgetExpired)
            throw new TimeoutException("O tempo limite do orçamento WMI terminou.");
    }

    public static List<T> Query<T>(
        string area,
        string wql,
        Func<WmiRow, T> map,
        string? scope = null,
        TimeSpan? timeout = null,
        CancellationToken cancellation = default) =>
        Query(area, wql, map, out _, scope, timeout, cancellation);

    public static List<T> Query<T>(
        string area,
        string wql,
        Func<WmiRow, T> map,
        out Exception? error,
        string? scope = null,
        TimeSpan? timeout = null,
        CancellationToken cancellation = default)
    {
        error = null;
        var list = new List<T>();
        try
        {
            using var lease = EnterOperation(timeout, cancellation);
            var conn = new ConnectionOptions { Timeout = lease.Timeout };
            var ms = new ManagementScope(string.IsNullOrWhiteSpace(scope) ? DefaultScope : scope, conn);
            var opts = new System.Management.EnumerationOptions { Timeout = lease.Timeout, ReturnImmediately = true, Rewindable = false };
            using var searcher = new ManagementObjectSearcher(ms, new ObjectQuery(wql), opts);
            using var results = searcher.Get();
            foreach (ManagementBaseObject obj in results)
            {
                EnsureBudget(lease.Token);
                using (obj)
                    list.Add(map(new WmiRow(obj)));
            }
            return list;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException or TimeoutException or OperationCanceledException)
        {
            AppLog.Debug(area, ex);
            error = ex;
            return list;
        }
    }

    public static int Count(
        string area,
        string wql,
        string? scope = null,
        TimeSpan? timeout = null,
        CancellationToken cancellation = default) =>
        Count(area, wql, out _, scope, timeout, cancellation);

    public static int Count(
        string area,
        string wql,
        out Exception? error,
        string? scope = null,
        TimeSpan? timeout = null,
        CancellationToken cancellation = default)
    {
        error = null;
        int count = 0;
        try
        {
            using var lease = EnterOperation(timeout, cancellation);
            var conn = new ConnectionOptions { Timeout = lease.Timeout };
            var ms = new ManagementScope(string.IsNullOrWhiteSpace(scope) ? DefaultScope : scope, conn);
            var opts = new System.Management.EnumerationOptions { Timeout = lease.Timeout, ReturnImmediately = true, Rewindable = false };
            using var searcher = new ManagementObjectSearcher(ms, new ObjectQuery(wql), opts);
            using var results = searcher.Get();
            foreach (ManagementBaseObject obj in results)
            {
                EnsureBudget(lease.Token);
                using (obj)
                    count++;
            }
            return count;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException or TimeoutException or OperationCanceledException)
        {
            AppLog.Debug(area, ex);
            error = ex;
            return count;
        }
    }

    public static T? InvokeClassMethod<T>(
        string area,
        string scopePath,
        string className,
        string methodName,
        IReadOnlyDictionary<string, object?>? parameters,
        Func<WmiRow, T> map,
        TimeSpan? timeout = null,
        CancellationToken cancellation = default)
    {
        try
        {
            using var lease = EnterOperation(timeout, cancellation);
            var conn = new ConnectionOptions { Timeout = lease.Timeout };
            var ms = new ManagementScope(string.IsNullOrWhiteSpace(scopePath) ? DefaultScope : scopePath, conn);
            using var cls = new ManagementClass(ms, new ManagementPath(className), new ObjectGetOptions { Timeout = lease.Timeout });
            ManagementBaseObject? inParams = null;
            if (parameters is { Count: > 0 })
            {
                EnsureBudget(lease.Token);
                inParams = cls.GetMethodParameters(methodName);
                foreach (var kv in parameters)
                    inParams[kv.Key] = kv.Value;
            }
            EnsureBudget(lease.Token);
            using (inParams)
            using (var result = cls.InvokeMethod(methodName, inParams, new InvokeMethodOptions { Timeout = lease.Timeout }))
                return result != null ? map(new WmiRow(result)) : default;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException or TimeoutException or OperationCanceledException or InvalidCastException)
        {
            AppLog.Debug(area, ex);
            return default;
        }
    }

    public static DateTime? ParseDate(string? dmtf)
    {
        if (string.IsNullOrWhiteSpace(dmtf)) return null;
        try { return ManagementDateTimeConverter.ToDateTime(dmtf.Trim()); }
        catch { return null; }
    }

    public static string FormatDate(string? dmtf, string fallback = "—") =>
        ParseDate(dmtf)?.ToString("dd/MM/yyyy") ?? fallback;
}
