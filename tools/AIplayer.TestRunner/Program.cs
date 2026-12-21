using System.Reflection;

// Minimal in-process xUnit v2 runner used when VSTest testhost cannot open its
// parent process handle (for example in restricted Windows environments).
// It covers Fact/Theory/InlineData, sync and async tests, IDisposable /
// IAsyncDisposable, and xUnit skip exceptions used by this repository.

var assembly = Assembly.Load("AIplayer.Tests");
var passed = 0;
var skipped = 0;
var failures = new List<string>();
var stopwatch = System.Diagnostics.Stopwatch.StartNew();

static bool HasAttribute(CustomAttributeData attribute, string name) =>
    attribute.AttributeType.FullName == name;

var testClasses = assembly.GetTypes()
    .Where(type => type.IsClass && !type.IsAbstract)
    .OrderBy(type => type.FullName, StringComparer.Ordinal)
    .ToArray();

foreach (var type in testClasses)
{
    var tests = new List<(MethodInfo Method, object?[]? Args, string? Skip)>();
    foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
    {
        var attributes = method.GetCustomAttributesData();
        var fact = attributes.FirstOrDefault(attribute => HasAttribute(attribute, "Xunit.FactAttribute"));
        var theory = attributes.FirstOrDefault(attribute => HasAttribute(attribute, "Xunit.TheoryAttribute"));
        if (fact is null && theory is null) continue;

        string? skip = null;
        var skipProperty = (fact ?? theory)!.NamedArguments.FirstOrDefault(argument => argument.MemberName == "Skip");
        if (skipProperty.TypedValue.Value is string skipText) skip = skipText;

        if (theory is null)
        {
            tests.Add((method, null, skip));
            continue;
        }

        var inlineData = attributes.Where(attribute => HasAttribute(attribute, "Xunit.InlineDataAttribute")).ToArray();
        foreach (var data in inlineData)
        {
            var firstArgument = data.ConstructorArguments[0].Value;
            var rowArguments = firstArgument is System.Collections.ObjectModel.ReadOnlyCollection<CustomAttributeTypedArgument> typed
                ? typed.Select(argument => argument.Value).ToArray()
                : data.ConstructorArguments.Select(argument => argument.Value).ToArray();
            tests.Add((method, rowArguments, skip));
        }
        if (inlineData.Length == 0) tests.Add((method, [], skip));
    }

    foreach (var (method, rowArguments, skip) in tests)
    {
        var name = $"{type.Name}.{method.Name}" + (rowArguments is { Length: > 0 }
            ? $"({string.Join(", ", rowArguments.Select(argument => argument?.ToString() ?? "null"))})"
            : string.Empty);
        if (skip is not null)
        {
            skipped++;
            continue;
        }

        object? instance = null;
        try
        {
            if (!method.IsStatic) instance = Activator.CreateInstance(type);
            var result = method.Invoke(instance, rowArguments);
            if (result is Task task) await task.ConfigureAwait(false);
            else if (result is ValueTask valueTask) await valueTask.ConfigureAwait(false);
            passed++;
        }
        catch (Exception exception)
        {
            var actual = exception is TargetInvocationException { InnerException: { } inner } ? inner : exception;
            if (actual.GetType().FullName?.Contains("Skip", StringComparison.OrdinalIgnoreCase) == true)
            {
                skipped++;
            }
            else
            {
                var frame = actual.StackTrace?.Split('\n').FirstOrDefault(line => line.Contains("AIplayer.Tests"))?.Trim();
                failures.Add($"{name}: {actual.GetType().Name}: {actual.Message}{(frame is null ? string.Empty : " @ " + frame)}");
            }
        }
        finally
        {
            if (instance is IAsyncDisposable asyncDisposable) await asyncDisposable.DisposeAsync().ConfigureAwait(false);
            else if (instance is IDisposable disposable) disposable.Dispose();
        }
    }
}

foreach (var failure in failures) Console.WriteLine("FAIL " + failure);
var total = passed + skipped + failures.Count;
Console.WriteLine($"TOTAL={total} PASSED={passed} FAILED={failures.Count} SKIPPED={skipped} in {stopwatch.Elapsed.TotalSeconds:F1}s");
if (total == 0) Console.WriteLine("No tests were discovered.");
return failures.Count == 0 && total > 0 ? 0 : 1;