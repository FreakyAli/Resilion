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
| Untyped_Async_HappyPath | 128.05 ns | 0.658 ns | 0.944 ns |  1.00 |    0.01 | 0.0143 |     120 B |        1.00 |
| Untyped_Sync_HappyPath  |  58.10 ns | 0.724 ns | 1.061 ns |  0.45 |    0.01 | 0.0143 |     120 B |        1.00 |
| Typed_Async_HappyPath   | 122.66 ns | 0.773 ns | 1.133 ns |  0.96 |    0.01 | 0.0114 |      96 B |        0.80 |
| Typed_Sync_HappyPath    |  50.73 ns | 0.998 ns | 1.366 ns |  0.40 |    0.01 | 0.0114 |      96 B |        0.80 |
| Typed_Async_TwoRetries  | 235.55 ns | 1.144 ns | 1.566 ns |  1.84 |    0.02 | 0.0143 |     120 B |        1.00 |
| Typed_Sync_TwoRetries   |  82.08 ns | 0.551 ns | 0.772 ns |  0.64 |    0.01 | 0.0143 |     120 B |        1.00 |
