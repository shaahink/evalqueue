using EvalQueue.Core.Jobs;
using EvalQueue.Core.Llm;
using EvalQueue.Core.Llm.Simulation;
using Microsoft.Extensions.Options;

namespace EvalQueue.Infrastructure.Llm;

/// <summary>One simulator per provider. No real provider is ever called.</summary>
internal sealed class SimulatedLlmClientResolver : ILlmClientResolver
{
    private readonly Dictionary<LlmProvider, ILlmClient> _clients;

    public SimulatedLlmClientResolver(IOptions<SimulatorOptions> options, TimeProvider clock) =>
        _clients = Enum.GetValues<LlmProvider>().ToDictionary(
            provider => provider,
            provider => (ILlmClient)new SimulatedLlmClient(provider, options.Value, clock, Random.Shared));

    public ILlmClient ForProvider(LlmProvider provider) => _clients[provider];
}
