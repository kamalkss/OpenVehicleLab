using System.Reflection;
using NUnit.Framework;

namespace OpenVehicleLab.Desktop.Tests.Can;

/// <summary>
/// The ordinary build has no serial code at all. The car build does, on purpose (it opens a port behind a grant),
/// so there the guard narrows to the types that must still never touch a port.
/// </summary>
internal static class SerialFreeGuard
{
    private const BindingFlags Everything =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    public static void AssertAssembly(Assembly assembly)
    {
        Assert.That(assembly.GetReferencedAssemblies().Select(r => r.Name), Does.Not.Contain("System.IO.Ports"));
        Assert.That(assembly.GetTypes().Select(t => t.FullName), Has.None.Contains("SerialPort"));
    }

    /// <summary>Fields, properties, parameters and return types, including nested types and async state machines.</summary>
    public static void AssertTypeSignatures(Type type)
    {
        IEnumerable<Type> used = type.GetFields(Everything).Select(f => f.FieldType)
            .Concat(type.GetProperties(Everything).Select(p => p.PropertyType))
            .Concat(type.GetConstructors(Everything).SelectMany(c => c.GetParameters()).Select(p => p.ParameterType))
            .Concat(type.GetMethods(Everything).SelectMany(m => m.GetParameters().Select(p => p.ParameterType).Append(m.ReturnType)));
        Assert.That(used.Select(t => t.ToString()), Has.None.Contains("System.IO.Ports"), type.FullName);

        foreach (Type nested in type.GetNestedTypes(Everything))
        {
            AssertTypeSignatures(nested);
        }
    }
}
