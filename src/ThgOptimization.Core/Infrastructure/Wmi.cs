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

    public T? Invoke<T>(string area, string methodName, IReadOnlyDictionary<string, object?>? args, Func<WmiRow, T> map)
    {
        if (_obj is not ManagementObject mo) return default;
        try
        {
            ManagementBaseObject? inParams = null;
            if (args is { Count: > 0 })
            {
                inParams = mo.GetMethodParameters(methodName);
                foreach (var kv in args)
                    inParams[kv.Key] = kv.Value;
            }
            using (inParams)
            using (var output = mo.InvokeMethod(methodName, inParams, null))
                return output != null ? map(new WmiRow(output)) : default;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException or TimeoutException or InvalidCastException)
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

    public static List<T> Query<T>(
        string area,
        string wql,
        Func<WmiRow, T> map,
        string? scope = null,
        TimeSpan? timeout = null) =>
        Query(area, wql, map, out _, scope, timeout);

    public static List<T> Query<T>(
        string area,
        string wql,
        Func<WmiRow, T> map,
        out Exception? error,
        string? scope = null,
        TimeSpan? timeout = null)
    {
        error = null;
        var list = new List<T>();
        try
        {
            TimeSpan t = timeout ?? DefaultTimeout;
            var conn = new ConnectionOptions { Timeout = t };
            var ms = new ManagementScope(string.IsNullOrWhiteSpace(scope) ? DefaultScope : scope, conn);
            var opts = new System.Management.EnumerationOptions { Timeout = t, ReturnImmediately = true, Rewindable = false };
            using var searcher = new ManagementObjectSearcher(ms, new ObjectQuery(wql), opts);
            using var results = searcher.Get();
            foreach (ManagementBaseObject obj in results)
            {
                using (obj)
                    list.Add(map(new WmiRow(obj)));
            }
            return list;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException or TimeoutException)
        {
            AppLog.Debug(area, ex);
            error = ex;
            return new List<T>();
        }
    }

    public static int Count(
        string area,
        string wql,
        string? scope = null,
        TimeSpan? timeout = null) =>
        Count(area, wql, out _, scope, timeout);

    public static int Count(
        string area,
        string wql,
        out Exception? error,
        string? scope = null,
        TimeSpan? timeout = null)
    {
        error = null;
        try
        {
            TimeSpan t = timeout ?? DefaultTimeout;
            var conn = new ConnectionOptions { Timeout = t };
            var ms = new ManagementScope(string.IsNullOrWhiteSpace(scope) ? DefaultScope : scope, conn);
            var opts = new System.Management.EnumerationOptions { Timeout = t, ReturnImmediately = true, Rewindable = false };
            using var searcher = new ManagementObjectSearcher(ms, new ObjectQuery(wql), opts);
            using var results = searcher.Get();
            int count = 0;
            foreach (ManagementBaseObject obj in results)
            {
                using (obj)
                    count++;
            }
            return count;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException or TimeoutException)
        {
            AppLog.Debug(area, ex);
            error = ex;
            return 0;
        }
    }

    public static T? InvokeClassMethod<T>(
        string area,
        string scopePath,
        string className,
        string methodName,
        IReadOnlyDictionary<string, object?>? parameters,
        Func<WmiRow, T> map,
        TimeSpan? timeout = null)
    {
        try
        {
            TimeSpan t = timeout ?? DefaultTimeout;
            var conn = new ConnectionOptions { Timeout = t };
            var ms = new ManagementScope(string.IsNullOrWhiteSpace(scopePath) ? DefaultScope : scopePath, conn);
            using var cls = new ManagementClass(ms, new ManagementPath(className), null);
            ManagementBaseObject? inParams = null;
            if (parameters is { Count: > 0 })
            {
                inParams = cls.GetMethodParameters(methodName);
                foreach (var kv in parameters)
                    inParams[kv.Key] = kv.Value;
            }
            using (inParams)
            using (var result = cls.InvokeMethod(methodName, inParams, null))
                return result != null ? map(new WmiRow(result)) : default;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException or TimeoutException or InvalidCastException)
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
