using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using GateSight.Domain.Consensus;
using GateSight.Domain.Decisions;
using GateSight.Domain.Plates;
using GateSight.Domain.Policies;
using GateSight.Storage.Cache;

BenchmarkSwitcher.FromAssembly(typeof(HotPathBenchmarks).Assembly).Run(args);

[MemoryDiagnoser]
public class HotPathBenchmarks
{
    private FrozenPolicyCache _policyCache = null!;
    private AntiPassbackGuard _antiPassback = null!;
    private GateDecisionEngine _decisionEngine = null!;
    private MultiFrameConsensusAggregator _consensus = null!;

    private const string ValidMercosulClean = "ABC1D23";
    private const string ValidMercosulCorrected = "A8C-1D2O";
    private const string ValidLegacyClean = "XYZ1234";
    private const string InvalidNoise = "NOISE-999999";
    private const string InvalidTooShort = "AB12";
    private const string KnownPolicyPlate = "PLT5A42";
    private const string UnknownPolicyPlate = "ZZZ9Z99";

    [GlobalSetup]
    public void Setup()
    {
        // Populate L1 FrozenDictionary with 10,000 policies (realistic large campus / mall edge node)
        var policies = new List<PlatePolicy>(10_000);
        for (var i = 0; i < 10_000; i++)
        {
            var plate = $"PLT{i / 1000:D1}{(char)('A' + ((i / 100) % 26))}{i % 100:D2}";
            var rule = (i % 50 == 0) ? AccessRule.Blacklisted : AccessRule.Authorized;
            policies.Add(new PlatePolicy(plate, rule, VehicleType.Standard));
        }

        _policyCache = new FrozenPolicyCache(policies);
        _antiPassback = new AntiPassbackGuard(new AntiPassbackOptions { CooldownDuration = TimeSpan.Zero });
        _decisionEngine = new GateDecisionEngine(_policyCache, _antiPassback, new GateDecisionOptions { Mode = GateMode.StrictWhitelistOnly });
        _consensus = new MultiFrameConsensusAggregator();
    }

    [Benchmark(Description = "Normalizer: Invalid noise (target: 0 B)")]
    public PlateNormalizationResult Normalize_InvalidNoise() =>
        MercosulPlateNormalizer.Normalize(InvalidNoise.AsSpan(), 0.85);

    [Benchmark(Description = "Normalizer: Invalid short (target: 0 B)")]
    public PlateNormalizationResult Normalize_InvalidShort() =>
        MercosulPlateNormalizer.Normalize(InvalidTooShort.AsSpan(), 0.85);

    [Benchmark(Description = "Normalizer: Valid Mercosul clean")]
    public PlateNormalizationResult Normalize_ValidMercosul() =>
        MercosulPlateNormalizer.Normalize(ValidMercosulClean.AsSpan(), 0.95);

    [Benchmark(Description = "Normalizer: Valid Mercosul + OCR correction")]
    public PlateNormalizationResult Normalize_ValidMercosulCorrected() =>
        MercosulPlateNormalizer.Normalize(ValidMercosulCorrected.AsSpan(), 0.92);

    [Benchmark(Description = "Normalizer: Valid Legacy clean")]
    public PlateNormalizationResult Normalize_ValidLegacy() =>
        MercosulPlateNormalizer.Normalize(ValidLegacyClean.AsSpan(), 0.95);

    [Benchmark(Description = "Normalizer Span TryNormalize (target: 0 B)")]
    public bool TryNormalize_ValidMercosul_ZeroAlloc()
    {
        Span<char> buffer = stackalloc char[MercosulPlateNormalizer.PlateLength];
        return MercosulPlateNormalizer.TryNormalize(ValidMercosulCorrected.AsSpan(), buffer, 0.92, out _, out _, out _);
    }

    [Benchmark(Description = "L1 FrozenPolicyCache lookup (10k policies, string hit, 0 B)")]
    public bool PolicyCache_StringHit() =>
        _policyCache.TryGetPolicy(KnownPolicyPlate, out _);

    [Benchmark(Description = "L1 FrozenPolicyCache lookup (10k policies, Span hit, 0 B)")]
    public bool PolicyCache_SpanHit() =>
        _policyCache.TryGetPolicy(KnownPolicyPlate.AsSpan(), out _);

    [Benchmark(Description = "L1 FrozenPolicyCache lookup (10k policies, Span miss, 0 B)")]
    public bool PolicyCache_SpanMiss() =>
        _policyCache.TryGetPolicy(UnknownPolicyPlate.AsSpan(), out _);

    [Benchmark(Description = "Hot Path: Span Normalize + L1 Policy Lookup (0 B)")]
    public bool NormalizeAndPolicyLookup_ZeroAlloc()
    {
        Span<char> buffer = stackalloc char[MercosulPlateNormalizer.PlateLength];
        if (!MercosulPlateNormalizer.TryNormalize("PLT-5A42".AsSpan(), buffer, 0.94, out _, out _, out _))
        {
            return false;
        }

        return _policyCache.TryGetPolicy(buffer, out _);
    }

    [Benchmark(Description = "GateDecisionEngine: Evaluate authorized plate")]
    public DecisionOutcome DecisionEngine_EvaluateAuthorized() =>
        _decisionEngine.Evaluate("GATE-N1", KnownPolicyPlate, PlateFormat.Mercosul, 0.95, 3).Outcome;

    [Benchmark(Description = "Consensus: 3-frame weighted quorum cycle")]
    public ConsensusStatus Consensus_ThreeFrameCycle()
    {
        _consensus.Observe("GATE-BM", ValidMercosulClean, PlateFormat.Mercosul, 0.90);
        _consensus.Observe("GATE-BM", ValidMercosulClean, PlateFormat.Mercosul, 0.91);
        return _consensus.Observe("GATE-BM", ValidMercosulClean, PlateFormat.Mercosul, 0.92).Status;
    }
}
