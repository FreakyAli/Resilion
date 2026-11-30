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
| Bare_HappyPath                     |   222.3 ns |  0.80 ns |  1.12 ns |  1.00 |    0.01 | 0.0956 |     800 B |        1.00 |
| Resilion_StandardHandler_HappyPath | 1,043.7 ns | 21.85 ns | 31.34 ns |  4.69 |    0.14 | 0.2174 |    1832 B |        2.29 |
| Polly_StandardHandler_HappyPath    | 1,160.4 ns | 11.96 ns | 17.53 ns |  5.22 |    0.08 | 0.1450 |    1224 B |        1.53 |
| Resilion_StandardHandler_OneRetry  | 1,498.6 ns | 25.90 ns | 37.15 ns |  6.74 |    0.17 | 0.2823 |    2376 B |        2.97 |
| Polly_StandardHandler_OneRetry     | 1,750.0 ns | 14.22 ns | 20.39 ns |  7.87 |    0.10 | 0.1869 |    1576 B |        1.97 |
