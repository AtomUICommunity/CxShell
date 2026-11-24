using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using CxShell.Services;

namespace CxShell.Tests;

internal static class AgentRuntimeTestJsonInitializer
{
    private static readonly JsonSerializerOptions CamelCaseTestOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        TypeInfoResolver = JsonTypeInfoResolver.Combine(
            AppCamelCaseJsonContext.Default,
            new DefaultJsonTypeInfoResolver())
    };

    [ModuleInitializer]
    internal static void Initialize()
    {
        AppJsonOptions.TestCamelCaseTypeInfoFallback =
            static type => CamelCaseTestOptions.GetTypeInfo(type);
    }
}
