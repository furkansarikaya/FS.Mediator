using System.Reflection;
using System.Reflection.Emit;
using FS.Mediator.Extensions;

namespace FS.Mediator.Tests.Registration;

/// <summary>
/// Guards against options that can be set but that no behavior acts on. Every public settable property of every public
/// <c>*Options</c> type in FS.Mediator must have its getter called (or its address taken, e.g. for a delegate) by IL
/// somewhere in the library outside the options type itself; reads inside the options type (its <c>Validate</c>, for
/// example) do not count. Calls are matched by metadata token: options types are non-generic and live in the library,
/// so every call site references the getter's MethodDef token directly.
/// </summary>
public class OptionsUsageGuardTests
{
    private static readonly Assembly Library = typeof(ServiceCollectionExtensions).Assembly;

    [Fact]
    public void Every_public_option_is_read_by_library_code_outside_its_options_type()
    {
        var optionTypes = Library.GetExportedTypes()
            .Where(t => t is { IsClass: true } && t.Name.EndsWith("Options", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(optionTypes);

        var calledTokens = CollectCalledMethodTokens(Library, excludeDeclaringTypes: optionTypes);

        var unread = optionTypes
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(p => p.SetMethod is { IsPublic: true } && p.GetMethod is not null)
            .Where(p => !calledTokens.Contains(p.GetMethod!.MetadataToken))
            .Select(p => $"{p.DeclaringType!.Name}.{p.Name}")
            .Order()
            .ToList();

        Assert.True(unread.Count == 0,
            "Options that no library code reads (implement them or remove them): " + string.Join(", ", unread));
    }

    [Fact]
    public void Scanner_sees_option_reads_in_behaviors_lambdas_and_async_state_machines()
    {
        // Sanity check of the scanner itself: options known to be read from a constructor, from an async state machine
        // (MoveNext of a nested compiler-generated type) and from a lambda closure.
        var tokens = CollectCalledMethodTokens(Library, excludeDeclaringTypes: []);

        Assert.Contains(Getter<Features.Timeout.Models.Options.TimeoutOptions>(nameof(Features.Timeout.Models.Options.TimeoutOptions.DefaultTimeout)), tokens);
        Assert.Contains(Getter<Features.Retry.Models.Options.StreamingRetryOptions>(nameof(Features.Retry.Models.Options.StreamingRetryOptions.ShouldRetryPredicate)), tokens);
        Assert.Contains(Getter<Features.Backpressure.Models.Options.BackpressureOptions>(nameof(Features.Backpressure.Models.Options.BackpressureOptions.Strategy)), tokens);
    }

    private static int Getter<T>(string property) => typeof(T).GetProperty(property)!.GetMethod!.MetadataToken;

    /// <summary>
    /// MethodDef/MemberRef tokens referenced by call, callvirt, newobj, ldftn and ldvirtftn in every method body of the
    /// assembly, skipping methods declared in (or nested in) <paramref name="excludeDeclaringTypes"/>.
    /// </summary>
    private static HashSet<int> CollectCalledMethodTokens(Assembly assembly, IReadOnlyCollection<Type> excludeDeclaringTypes)
    {
        var excluded = excludeDeclaringTypes.ToHashSet();
        var tokens = new HashSet<int>();
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                                 BindingFlags.Static | BindingFlags.DeclaredOnly;

        foreach (var type in assembly.GetTypes())
        {
            if (IsWithin(type, excluded)) continue;

            IEnumerable<MethodBase> methods = type.GetMethods(all);
            methods = methods.Concat(type.GetConstructors(all));
            foreach (var method in methods)
            {
                var il = method.GetMethodBody()?.GetILAsByteArray();
                if (il is not null) ScanIl(il, tokens);
            }
        }

        return tokens;
    }

    private static bool IsWithin(Type type, HashSet<Type> excluded)
    {
        for (var t = type; t is not null; t = t.DeclaringType)
        {
            if (excluded.Contains(t)) return true;
        }
        return false;
    }

    private static readonly OpCode[] OneByteOpCodes = new OpCode[0x100];
    private static readonly OpCode[] TwoByteOpCodes = new OpCode[0x100];

    static OptionsUsageGuardTests()
    {
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not OpCode code) continue;
            var value = (ushort)code.Value;
            if (code.Size == 1) OneByteOpCodes[value] = code;
            else TwoByteOpCodes[value & 0xFF] = code;
        }
    }

    private static void ScanIl(byte[] il, HashSet<int> tokens)
    {
        var position = 0;
        while (position < il.Length)
        {
            OpCode code;
            var first = il[position++];
            if (first == 0xFE)
            {
                code = TwoByteOpCodes[il[position++]];
            }
            else
            {
                code = OneByteOpCodes[first];
            }

            if (code == OpCodes.Call || code == OpCodes.Callvirt || code == OpCodes.Newobj ||
                code == OpCodes.Ldftn || code == OpCodes.Ldvirtftn)
            {
                tokens.Add(BitConverter.ToInt32(il, position));
            }

            position += OperandSize(code.OperandType, il, position);
        }
    }

    private static int OperandSize(OperandType operandType, byte[] il, int position) => operandType switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, position),
        _ => 4 // InlineBrTarget, InlineField, InlineI, InlineMethod, InlineSig, InlineString, InlineTok, InlineType, ShortInlineR
    };
}
