using System.Reflection;
using Xunit;

namespace SonicBoost.Tests;

internal static class Program
{
    private static async Task<int> Main()
    {
        var passed = 0;
        var failed = new List<string>();
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var type in assembly.GetTypes().OrderBy(t => t.FullName))
        {
            var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
                .OrderBy(m => m.Name).ToList();
            foreach (var method in methods)
            {
                if (method.GetCustomAttribute<FactAttribute>() is null)
                    continue;

                var theory = method.GetCustomAttribute<TheoryAttribute>();
                var rows = theory is null
                    ? new[] { Array.Empty<object?>() }
                    : method.GetCustomAttributes<InlineDataAttribute>()
                        .Select(a => a.GetData(method).First().ToArray()).ToArray();
                foreach (var args in rows)
                {
                    var label = type.Name + "." + method.Name +
                        (args.Length == 0 ? "" : "(" + string.Join(", ", args.Select(a => a?.ToString() ?? "null")) + ")");
                    try
                    {
                        var instance = method.IsStatic ? null : Activator.CreateInstance(type);
                        if (method.Invoke(instance, args) is Task task)
                            await task;
                        Console.WriteLine("PASS " + label);
                        passed++;
                    }
                    catch (TargetInvocationException ex)
                    {
                        var detail = Environment.GetEnvironmentVariable("SONICBOOST_TEST_TRACE") == "1"
                            ? ex.InnerException?.ToString()
                            : ex.InnerException?.Message;
                        failed.Add(label + ": " + (detail ?? ex.Message));
                        Console.WriteLine("FAIL " + label + (Environment.GetEnvironmentVariable("SONICBOOST_TEST_TRACE") == "1" ? "\n" + detail : ""));
                    }
                    catch (Exception ex)
                    {
                        failed.Add(label + ": " + ex.Message);
                        Console.WriteLine("FAIL " + label);
                    }
                }
            }
        }
        Console.WriteLine($"SonicBoost tests: passed={passed}, failed={failed.Count}");
        foreach (var failure in failed)
            Console.WriteLine("  " + failure);
        return failed.Count == 0 ? 0 : 1;
    }
}
