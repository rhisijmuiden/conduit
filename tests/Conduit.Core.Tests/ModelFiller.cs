using System.Collections;
using System.Reflection;
using System.Text.Json.Serialization;
using Conduit.Core.Model;

namespace Conduit.Core.Tests;

/// <summary>
/// Fills every public settable property of the model through reflection with a value that differs from the
/// default, so tests notice a property that a hand-written cloner / comparer forgets.
/// </summary>
internal static class ModelFiller
{
    private static int s_counter;

    public static T Fill<T>() where T : new() => (T)Fill(typeof(T), depth: 0);

    /// <summary>Every property differs from <paramref name="current"/>, or from the defaults when that is null.</summary>
    public static object Fill(Type type, int depth, object? current = null)
    {
        var obj = Activator.CreateInstance(type)!;
        foreach (var p in Properties(type))
            p.SetValue(obj, ValueFor(p.PropertyType, p.GetValue(current ?? obj), depth));
        return obj;
    }

    /// <summary>Serialized, settable properties of a model type.</summary>
    public static IEnumerable<PropertyInfo> Properties(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanWrite && p.GetCustomAttribute<JsonIgnoreAttribute>() is null);

    public static bool IsModelType(Type t) => t.Namespace == typeof(HostEntry).Namespace && t.IsClass;

    /// <summary>A value of <paramref name="type"/> that is not equal to <paramref name="current"/>.</summary>
    public static object? ValueFor(Type type, object? current, int depth)
    {
        var n = Interlocked.Increment(ref s_counter);
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (underlying == typeof(string)) return $"v{n}";
        if (underlying == typeof(Guid)) return Guid.NewGuid();
        if (underlying == typeof(bool)) return current is bool b ? !b : true;
        if (underlying == typeof(int)) return (current is int i ? i : 0) + 1000 + n;
        if (underlying == typeof(DateTimeOffset)) return new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero).AddMinutes(n);
        if (underlying.IsEnum)
        {
            var values = Enum.GetValues(underlying);
            foreach (var v in values)
                if (!Equals(v, current)) return v;
            throw new InvalidOperationException($"No second value for {underlying}.");
        }
        if (underlying.IsGenericType && underlying.GetGenericTypeDefinition() == typeof(List<>))
        {
            var item = underlying.GetGenericArguments()[0];
            var list = (IList)Activator.CreateInstance(underlying)!;
            // Folders recurse once so nested folders are covered without blowing up.
            var count = item == typeof(Folder) && depth >= 2 ? 0 : 2;
            for (var k = 0; k < count; k++)
                list.Add(ValueFor(item, null, depth + 1));
            return list;
        }
        if (IsModelType(underlying)) return Fill(underlying, depth + 1, current);
        throw new NotSupportedException($"ModelFiller does not know {type}. Add it here.");
    }
}
