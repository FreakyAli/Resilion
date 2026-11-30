```

BenchmarkDotNet v0.14.0, macOS 27.2 (26B123) [Darwin 27.2.0]
Apple M4 Pro, 1 CPU, 14 logical and 14 physical cores
.NET SDK 10.0.100
  [Host]    : .NET 8.0.11 (8.0.1124.51707), Arm64 RyuJIT AdvSIMD
  MediumRun : .NET 8.0.11 (8.0.1124.51707), Arm64 RyuJIT AdvSIMD

Job=MediumRun  IterationCount=15  LaunchCount=2  
WarmupCount=10  

```
| Method                  | Mean      | Error    | StdDev   | Ratio | RatioSD | Gen0   | Allocated | Alloc Ratio |
|------------------------ |----------:|---------:|---------:|------:|--------:|-------:|----------:|------------:|
| Untyped_Async_HappyPath | 131.51 ns | 1.041 ns | 1.493 ns |  1.00 |    0.02 | 0.0229 |     192 B |        1.00 |
| Untyped_Sync_HappyPath  |  57.94 ns | 0.810 ns | 1.213 ns |  0.44 |    0.01 | 0.0229 |     192 B |        1.00 |
| Typed_Async_HappyPath   | 125.41 ns | 2.005 ns | 2.744 ns |  0.95 |    0.02 | 0.0229 |     192 B |        1.00 |
| Typed_Sync_HappyPath    |  58.24 ns | 0.332 ns | 0.454 ns |  0.44 |    0.01 | 0.0229 |     192 B |        1.00 |
| Typed_Async_TwoRetries  | 241.51 ns | 2.158 ns | 3.230 ns |  1.84 |    0.03 | 0.0257 |     216 B |        1.12 |
| Typed_Sync_TwoRetries   |  93.05 ns | 1.125 ns | 1.683 ns |  0.71 |    0.01 | 0.0257 |     216 B |        1.12 |
