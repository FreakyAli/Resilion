```

BenchmarkDotNet v0.14.0, macOS 27.2 (26B123) [Darwin 27.2.0]
Apple M4 Pro, 1 CPU, 14 logical and 14 physical cores
.NET SDK 10.0.100
  [Host]    : .NET 8.0.11 (8.0.1124.51707), Arm64 RyuJIT AdvSIMD
  MediumRun : .NET 8.0.11 (8.0.1124.51707), Arm64 RyuJIT AdvSIMD

Job=MediumRun  IterationCount=15  LaunchCount=2  
WarmupCount=10  

```
| Method                       | Mean        | Error     | StdDev     | Median      | Ratio | RatioSD | Gen0   | Allocated | Alloc Ratio |
|----------------------------- |------------:|----------:|-----------:|------------:|------:|--------:|-------:|----------:|------------:|
| DirectCall                   |   0.0110 ns | 0.0122 ns |  0.0175 ns |   0.0028 ns |     ? |       ? |      - |         - |           ? |
| Resilion_Empty               |  74.4323 ns | 4.4551 ns |  6.2454 ns |  71.4620 ns |     ? |       ? | 0.0114 |      96 B |           ? |
| Polly_Empty                  |  59.2267 ns | 0.4170 ns |  0.5846 ns |  59.0808 ns |     ? |       ? |      - |         - |           ? |
| Resilion_Retry_HappyPath     | 129.0865 ns | 0.6305 ns |  0.8630 ns | 128.9709 ns |     ? |       ? | 0.0229 |     192 B |           ? |
| Polly_Retry_HappyPath        | 167.4565 ns | 1.4921 ns |  2.1871 ns | 168.1671 ns |     ? |       ? |      - |         - |           ? |
| Resilion_Composite_HappyPath | 476.8144 ns | 8.3108 ns | 12.4392 ns | 473.6471 ns |     ? |       ? | 0.1335 |    1120 B |           ? |
| Polly_Composite_HappyPath    | 738.0296 ns | 3.0719 ns |  4.5028 ns | 738.5446 ns |     ? |       ? |      - |         - |           ? |
| Resilion_Retry_Sync          |  58.7551 ns | 0.2943 ns |  0.4313 ns |  58.7409 ns |     ? |       ? | 0.0229 |     192 B |           ? |
