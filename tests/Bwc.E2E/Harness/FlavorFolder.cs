using System.Reflection;
using System.Reflection.Emit;
using System.Text;

namespace Bwc.E2E.Harness;

/// <summary>
/// Writes small stand-ins of the published files, so the flavor guard can be tested with a mixed folder. An assembly
/// holds nothing but its flavor attribute, an app executable is empty, and BwcUpdate.exe holds only its marker.
/// </summary>
internal static class FlavorFolder
{
    /// <summary>A folder in which every app, one library and the update helper have the same flavor.</summary>
    internal static void Write(string folder, IEnumerable<string> apps, string flavor)
    {
        Directory.CreateDirectory(folder);
        foreach (string app in apps)
        {
            WriteAssembly(folder, app, flavor);
            File.WriteAllText(Path.Combine(folder, app + ".exe"), string.Empty);
        }

        WriteAssembly(folder, "Bwc.SecurityPolicy", flavor);
        WriteUpdateExe(folder, flavor);
    }

    /// <summary>Writes <c>name.dll</c> with the flavor attribute, or without one when the flavor is null.</summary>
    internal static void WriteAssembly(string folder, string name, string? flavor)
    {
        var attributes = new List<CustomAttributeBuilder>();
        if (flavor is not null)
        {
            ConstructorInfo constructor = typeof(AssemblyMetadataAttribute).GetConstructor([typeof(string), typeof(string)])!;
            attributes.Add(new CustomAttributeBuilder(constructor, [FlavorMetadata.AttributeName, flavor]));
        }

        var assembly = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly, attributes);
        _ = assembly.DefineDynamicModule(name);
        assembly.Save(Path.Combine(folder, name + ".dll"));
    }

    internal static void WriteUpdateExe(string folder, string flavor) =>
        File.WriteAllBytes(Path.Combine(folder, "BwcUpdate.exe"), Encoding.Unicode.GetBytes($"\0BwcUpdateFlavor={flavor}\0"));
}
