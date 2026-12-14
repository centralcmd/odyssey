using System.Reflection;
using System.Runtime.ExceptionServices;

namespace Odyssey.Client.Tests;

/// <summary>
/// Reaches a component's private state by name. A page that returns early off the browser
/// (<c>OperatingSystem.IsBrowser()</c>) loads nothing under bUnit, so a render test sets what its initialiser would
/// have left behind and calls the loads it would have started, then drives everything else through the rendered
/// markup. A renamed member fails with its name, never as a silent null.
/// </summary>
internal static class ComponentState
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public static void Set(object component, string name, object? value) => Field(component, name).SetValue(component, value);

    public static T Get<T>(object component, string name) => (T)Field(component, name).GetValue(component)!;

    /// <summary>
    /// Calls a private method; an async one's task is returned to await. An exception the method throws surfaces
    /// as itself, not wrapped in a <see cref="TargetInvocationException"/>.
    /// </summary>
    public static object? Invoke(object component, string name, params object?[] args)
    {
        var method = Method(component, name, args);
        try
        {
            return method.Invoke(component, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    public static Task Call(object component, string name, params object?[] args) =>
        (Task)Invoke(component, name, args)!;

    /// <summary>A private property's value, computed ones included.</summary>
    public static T Property<T>(object component, string name) =>
        (T)(component.GetType().GetProperty(name, Instance)
            ?? throw Renamed(component, name)).GetValue(component)!;

    private static FieldInfo Field(object component, string name)
    {
        for (var type = component.GetType(); type is not null; type = type.BaseType)
        {
            if (type.GetField(name, Instance | BindingFlags.DeclaredOnly) is { } field)
            {
                return field;
            }
        }

        throw Renamed(component, name);
    }

    /// <summary>
    /// The one method of that name whose parameters accept <paramref name="args"/>. Overloads are told apart by
    /// arity and argument type; two that both fit fail with a message, never an <see cref="AmbiguousMatchException"/>.
    /// </summary>
    private static MethodInfo Method(object component, string name, object?[] args)
    {
        var named = component.GetType().GetMethods(Instance).Where(m => m.Name == name).ToList();
        if (named.Count == 0)
        {
            throw Renamed(component, name);
        }

        var fitting = named.Where(m => Accepts(m.GetParameters(), args)).ToList();
        return fitting.Count switch
        {
            1 => fitting[0],
            0 => throw new InvalidOperationException(
                $"{component.GetType().Name}.{name} takes no ({Describe(args)}); its signature changed, update this test."),
            _ => throw new InvalidOperationException(
                $"{component.GetType().Name}.{name} has {fitting.Count} overloads that accept ({Describe(args)}); "
                + "pass arguments that pick one, or update this test."),
        };
    }

    private static bool Accepts(ParameterInfo[] parameters, object?[] args) =>
        parameters.Length == args.Length
        && parameters.Zip(args).All(p => p.Second is null
            ? !p.First.ParameterType.IsValueType || Nullable.GetUnderlyingType(p.First.ParameterType) is not null
            : p.First.ParameterType.IsInstanceOfType(p.Second));

    private static string Describe(object?[] args) =>
        string.Join(", ", args.Select(a => a?.GetType().Name ?? "null"));

    private static InvalidOperationException Renamed(object component, string name) =>
        new($"{component.GetType().Name}.{name} was renamed; update this test.");
}
