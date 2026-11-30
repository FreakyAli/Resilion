```

BenchmarkDotNet v0.14.0, macOS 27.2 (26B123) [Darwin 27.2.0]
Apple M4 Pro, 1 CPU, 14 logical and 14 physical cores
.NET SDK 10.0.100
  [Host]    : .NET 8.0.11 (8.0.1124.51707), Arm64 RyuJIT AdvSIMD
  MediumRun : .NET 8.0.11 (8.0.1124.51707), Arm64 RyuJIT AdvSIMD

Job=MediumRun  IterationCount=15  LaunchCount=2  
WarmupCount=10  

```
| Method                       | Mean        | Error     | StdDev    | Median      | Ratio | RatioSD | Gen0   | Allocated | Alloc Ratio |
|----------------------------- |------------:|----------:|----------:|------------:|------:|--------:|-------:|----------:|------------:|
| DirectCall                   |   0.0322 ns | 0.0288 ns | 0.0422 ns |   0.0030 ns |     ? |       ? |      - |         - |           ? |
| Resilion_Empty               |  79.2622 ns | 0.3918 ns | 0.5363 ns |  79.1536 ns |     ? |       ? | 0.0114 |      96 B |           ? |
| Polly_Empty                  |  59.3632 ns | 0.6017 ns | 0.8819 ns |  59.1764 ns |     ? |       ? |      - |         - |           ? |
| Resilion_Retry_HappyPath     | 125.5696 ns | 0.6639 ns | 0.9307 ns | 125.8442 ns |     ? |       ? | 0.0143 |     120 B |           ? |
| Polly_Retry_HappyPath        | 164.9422 ns | 0.5952 ns | 0.8536 ns | 164.8723 ns |     ? |       ? |      - |         - |           ? |
| Resilion_Composite_HappyPath | 497.8869 ns | 4.5605 ns | 6.6848 ns | 496.6358 ns |     ? |       ? | 0.0992 |     832 B |           ? |
| Polly_Composite_HappyPath    | 760.8268 ns | 4.5841 ns | 6.8612 ns | 760.7193 ns |     ? |       ? |      - |         - |           ? |
| Resilion_Retry_Sync          |  55.5341 ns | 0.7009 ns | 1.0273 ns |  55.8366 ns |     ? |       ? | 0.0143 |     120 B |           ? |
