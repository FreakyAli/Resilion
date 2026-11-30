```

BenchmarkDotNet v0.14.0, macOS 27.2 (26B123) [Darwin 27.2.0]
Apple M4 Pro, 1 CPU, 14 logical and 14 physical cores
.NET SDK 10.0.100
  [Host]    : .NET 8.0.11 (8.0.1124.51707), Arm64 RyuJIT AdvSIMD
  MediumRun : .NET 8.0.11 (8.0.1124.51707), Arm64 RyuJIT AdvSIMD

Job=MediumRun  IterationCount=15  LaunchCount=2  
WarmupCount=10  

```
| Method            | Mean            | Error         | StdDev        | Median          | Ratio     | RatioSD  | Gen0   | Allocated | Alloc Ratio |
|------------------ |----------------:|--------------:|--------------:|----------------:|----------:|---------:|-------:|----------:|------------:|
| EmptyPipeline     |        88.29 ns |      7.950 ns |     11.402 ns |        78.82 ns |      1.02 |     0.18 | 0.0114 |      96 B |        1.00 |
| Timeout_HappyPath |       186.85 ns |      0.713 ns |      1.022 ns |       186.68 ns |      2.15 |     0.27 | 0.0467 |     392 B |        4.08 |
| Timeout_Fires     | 1,356,674.14 ns | 11,747.194 ns | 17,582.648 ns | 1,354,720.42 ns | 15,612.83 | 1,954.07 |      - |    2213 B |       23.05 |
| CtsAndTimer_Only  |        42.14 ns |      0.149 ns |      0.223 ns |        42.15 ns |      0.48 |     0.06 | 0.0200 |     168 B |        1.75 |
