using System.Reflection;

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

    /// <summary>Calls a private method; an async one's task is returned to await.</summary>
    public static object? Invoke(object component, string name, params object?[] args) =>
        Method(component, name).Invoke(component, args);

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

    private static MethodInfo Method(object component, string name) =>
        component.GetType().GetMethod(name, Instance) ?? throw Renamed(component, name);

    private static InvalidOperationException Renamed(object component, string name) =>
        new($"{component.GetType().Name}.{name} was renamed; update this test.");
}
