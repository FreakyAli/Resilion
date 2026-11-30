```

BenchmarkDotNet v0.14.0, macOS 27.2 (26B123) [Darwin 27.2.0]
Apple M4 Pro, 1 CPU, 14 logical and 14 physical cores
.NET SDK 10.0.100
  [Host]    : .NET 8.0.11 (8.0.1124.51707), Arm64 RyuJIT AdvSIMD
  MediumRun : .NET 8.0.11 (8.0.1124.51707), Arm64 RyuJIT AdvSIMD

Job=MediumRun  IterationCount=15  LaunchCount=2  
WarmupCount=10  

```
| Method                  | Mean      | Error    | StdDev    | Ratio | RatioSD | Gen0   | Allocated | Alloc Ratio |
|------------------------ |----------:|---------:|----------:|------:|--------:|-------:|----------:|------------:|
| Untyped_Async_HappyPath | 129.66 ns | 1.062 ns |  1.489 ns |  1.00 |    0.02 | 0.0229 |     192 B |        1.00 |
| Untyped_Sync_HappyPath  |  61.21 ns | 1.575 ns |  2.259 ns |  0.47 |    0.02 | 0.0229 |     192 B |        1.00 |
| Typed_Async_HappyPath   | 125.71 ns | 0.893 ns |  1.309 ns |  0.97 |    0.01 | 0.0229 |     192 B |        1.00 |
| Typed_Sync_HappyPath    |  59.33 ns | 1.174 ns |  1.721 ns |  0.46 |    0.01 | 0.0229 |     192 B |        1.00 |
| Typed_Async_TwoRetries  | 253.05 ns | 2.360 ns |  3.230 ns |  1.95 |    0.03 | 0.0257 |     216 B |        1.12 |
| Typed_Sync_TwoRetries   | 100.20 ns | 7.433 ns | 11.126 ns |  0.77 |    0.08 | 0.0257 |     216 B |        1.12 |
