using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace OpenVehicleLab.Core.Tests.Testing;

/// <summary>
/// Generates a minimal, self-contained .NET console entry-point assembly in a temporary directory
/// that delegates directly to <see cref="ProcessRunnerChildProgram.Run"/> via <c>dotnet exec</c>.
/// </summary>
internal sealed class ProcessRunnerChildAssembly : IDisposable
{
    private readonly string _tempDirectory;

    private ProcessRunnerChildAssembly(
        string tempDirectory,
        string assemblyPath,
        string runtimeConfigPath
    )
    {
        _tempDirectory = tempDirectory;
        AssemblyPath = assemblyPath;
        RuntimeConfigPath = runtimeConfigPath;
    }

    public string AssemblyPath { get; }
    public string RuntimeConfigPath { get; }

    public static ProcessRunnerChildAssembly Create()
    {
        string tempDir = Path.Combine(
            Path.GetTempPath(),
            $"ovl-process-child-{Guid.NewGuid():N}"
        );
        Directory.CreateDirectory(tempDir);

        string childDllPath = Path.Combine(tempDir, "OvlTestProcessChild.dll");
        string testAssemblyPath = typeof(ProcessRunnerChildProgram).Assembly.Location;
        string testRuntimeConfigPath = Path.ChangeExtension(testAssemblyPath, ".runtimeconfig.json");

        if (!File.Exists(testRuntimeConfigPath))
        {
            throw new FileNotFoundException(
                $"Missing test runtimeconfig.json at '{testRuntimeConfigPath}'.",
                testRuntimeConfigPath
            );
        }

        try
        {
            EmitEntryPointAssembly(childDllPath, testAssemblyPath);
            return new ProcessRunnerChildAssembly(tempDir, childDllPath, testRuntimeConfigPath);
        }
        catch
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }

            throw;
        }
    }

    public IReadOnlyList<string> BuildDotnetExecArguments(params string[] childArguments)
    {
        var args = new List<string>(4 + childArguments.Length)
        {
            "exec",
            "--runtimeconfig",
            RuntimeConfigPath,
            AssemblyPath,
        };
        args.AddRange(childArguments);
        return args;
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    private static void EmitEntryPointAssembly(string outputDllPath, string testAssemblyPath)
    {
        var assemblyBuilder = new PersistedAssemblyBuilder(
            new AssemblyName("OvlTestProcessChild"),
            typeof(object).Assembly
        );
        ModuleBuilder moduleBuilder = assemblyBuilder.DefineDynamicModule("OvlTestProcessChild.dll");
        TypeBuilder typeBuilder = moduleBuilder.DefineType(
            "Program",
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed
        );
        MethodBuilder mainMethod = typeBuilder.DefineMethod(
            "Main",
            MethodAttributes.Public | MethodAttributes.Static,
            typeof(int),
            [typeof(string[])]
        );

        MethodInfo loadFromMethod =
            typeof(System.Reflection.Assembly).GetMethod(
                nameof(System.Reflection.Assembly.LoadFrom),
                [typeof(string)]
            ) ?? throw new InvalidOperationException("Assembly.LoadFrom(string) not found.");
        MethodInfo getTypeMethod =
            typeof(System.Reflection.Assembly).GetMethod(
                nameof(System.Reflection.Assembly.GetType),
                [typeof(string), typeof(bool)]
            ) ?? throw new InvalidOperationException("Assembly.GetType(string, bool) not found.");
        MethodInfo getMethodMethod =
            typeof(Type).GetMethod(nameof(Type.GetMethod), [typeof(string), typeof(BindingFlags)])
            ?? throw new InvalidOperationException("Type.GetMethod(string, BindingFlags) not found.");
        MethodInfo invokeMethod =
            typeof(MethodBase).GetMethod(
                nameof(MethodBase.Invoke),
                BindingFlags.Public | BindingFlags.Instance,
                null,
                [typeof(object), typeof(object[])],
                null
            ) ?? throw new InvalidOperationException("MethodBase.Invoke(object, object[]) not found.");

        ILGenerator il = mainMethod.GetILGenerator();
        il.Emit(OpCodes.Ldstr, testAssemblyPath);
        il.Emit(OpCodes.Call, loadFromMethod);
        il.Emit(
            OpCodes.Ldstr,
            typeof(ProcessRunnerChildProgram).FullName
                ?? throw new InvalidOperationException("Missing child program type name.")
        );
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Callvirt, getTypeMethod);
        il.Emit(OpCodes.Ldstr, nameof(ProcessRunnerChildProgram.Run));
        il.Emit(OpCodes.Ldc_I4, (int)(BindingFlags.Public | BindingFlags.Static));
        il.Emit(OpCodes.Callvirt, getMethodMethod);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Newarr, typeof(object));
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Stelem_Ref);
        il.Emit(OpCodes.Callvirt, invokeMethod);
        il.Emit(OpCodes.Unbox_Any, typeof(int));
        il.Emit(OpCodes.Ret);

        typeBuilder.CreateType();

        MetadataBuilder metadata = assemblyBuilder.GenerateMetadata(
            out BlobBuilder ilStream,
            out BlobBuilder mappedFieldData
        );
        var peBuilder = new ManagedPEBuilder(
            PEHeaderBuilder.CreateExecutableHeader(),
            new MetadataRootBuilder(metadata),
            ilStream,
            mappedFieldData,
            entryPoint: MetadataTokens.MethodDefinitionHandle(mainMethod.MetadataToken)
        );
        var peBlob = new BlobBuilder();
        peBuilder.Serialize(peBlob);

        using FileStream output = File.Create(outputDllPath);
        peBlob.WriteContentTo(output);
    }
}
