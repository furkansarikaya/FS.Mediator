using System.Reflection;
using System.Reflection.Emit;
using FS.Mediator.Features.RequestHandling.Interceptors;

namespace FS.Mediator.Tests.Registration;

/// <summary>
/// A run-time assembly holding concrete global interceptors. Global interceptors apply to every request,
/// so they must not live in the test assembly (every TestHost scans it); emitting them here lets the scan
/// rules for globals be exercised without touching other tests. Method bodies return null and are never
/// invoked by these tests.
/// </summary>
internal static class GlobalInterceptorAssembly
{
    private static readonly Lazy<Assembly> Built = new(Build);

    public static Assembly Instance => Built.Value;

    public static Type Both => Instance.GetType("Dyn.GlobalBothInterceptor", throwOnError: true)!;
    public static Type RequestOnly => Instance.GetType("Dyn.GlobalRequestOnlyInterceptor", throwOnError: true)!;
    public static Type ResponseOnly => Instance.GetType("Dyn.GlobalResponseOnlyInterceptor", throwOnError: true)!;

    private static Assembly Build()
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("FS.Mediator.Tests.DynamicGlobals"), AssemblyBuilderAccess.Run);
        var module = assembly.DefineDynamicModule("FS.Mediator.Tests.DynamicGlobals");

        Define(module, "Dyn.GlobalBothInterceptor", typeof(IGlobalRequestInterceptor), typeof(IGlobalResponseInterceptor));
        Define(module, "Dyn.GlobalRequestOnlyInterceptor", typeof(IGlobalRequestInterceptor));
        Define(module, "Dyn.GlobalResponseOnlyInterceptor", typeof(IGlobalResponseInterceptor));
        return assembly;
    }

    private static void Define(ModuleBuilder module, string name, params Type[] interfaces)
    {
        var type = module.DefineType(name, TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.Sealed);
        type.DefineDefaultConstructor(MethodAttributes.Public);

        foreach (var contract in interfaces)
        {
            type.AddInterfaceImplementation(contract);
            // Only the abstract interface members need a body; ShouldIntercept has a default implementation.
            foreach (var member in contract.GetMethods().Where(m => m.IsAbstract))
            {
                var parameters = member.GetParameters().Select(p => p.ParameterType).ToArray();
                var method = type.DefineMethod(
                    $"{contract.Name}.{member.Name}",
                    MethodAttributes.Private | MethodAttributes.Virtual | MethodAttributes.Final |
                    MethodAttributes.HideBySig | MethodAttributes.NewSlot,
                    member.ReturnType,
                    parameters);
                var il = method.GetILGenerator();
                il.Emit(OpCodes.Ldnull);
                il.Emit(OpCodes.Ret);
                type.DefineMethodOverride(method, member);
            }
        }

        type.CreateType();
    }
}
