```

BenchmarkDotNet v0.14.0, macOS 27.2 (26B123) [Darwin 27.2.0]
Apple M4 Pro, 1 CPU, 14 logical and 14 physical cores
.NET SDK 10.0.100
  [Host]    : .NET 8.0.11 (8.0.1124.51707), Arm64 RyuJIT AdvSIMD
  MediumRun : .NET 8.0.11 (8.0.1124.51707), Arm64 RyuJIT AdvSIMD

Job=MediumRun  IterationCount=15  LaunchCount=2  
WarmupCount=10  

```
| Method                             | Mean       | Error    | StdDev   | Ratio | RatioSD | Gen0   | Allocated | Alloc Ratio |
|----------------------------------- |-----------:|---------:|---------:|------:|--------:|-------:|----------:|------------:|
| Bare_HappyPath                     |   227.0 ns |  2.85 ns |  4.08 ns |  1.00 |    0.02 | 0.0956 |     800 B |        1.00 |
| Resilion_StandardHandler_HappyPath | 1,062.7 ns | 13.02 ns | 18.25 ns |  4.68 |    0.11 | 0.2670 |    2240 B |        2.80 |
| Polly_StandardHandler_HappyPath    | 1,165.4 ns | 12.28 ns | 17.21 ns |  5.14 |    0.12 | 0.1450 |    1224 B |        1.53 |
| Resilion_StandardHandler_OneRetry  | 1,604.2 ns | 12.36 ns | 18.51 ns |  7.07 |    0.15 | 0.3529 |    2952 B |        3.69 |
| Polly_StandardHandler_OneRetry     | 1,777.3 ns | 10.88 ns | 16.28 ns |  7.83 |    0.15 | 0.1869 |    1576 B |        1.97 |
