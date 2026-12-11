```

BenchmarkDotNet v0.14.0, macOS 27.2 (26B123) [Darwin 27.2.0]
Apple M4 Pro, 1 CPU, 14 logical and 14 physical cores
.NET SDK 10.0.100
  [Host]    : .NET 8.0.11 (8.0.1124.51707), Arm64 RyuJIT AdvSIMD
  MediumRun : .NET 8.0.11 (8.0.1124.51707), Arm64 RyuJIT AdvSIMD

Job=MediumRun  IterationCount=15  LaunchCount=2  
WarmupCount=10  

```
| Method                         | Concurrency | Mean      | Error    | StdDev   | Gen0   | Allocated |
|------------------------------- |------------ |----------:|---------:|---------:|-------:|----------:|
| **Closed_MixedTraffic_Concurrent** | **1**           |  **71.76 ns** | **0.413 ns** | **0.593 ns** | **0.0229** |     **192 B** |
| **Closed_MixedTraffic_Concurrent** | **4**           | **147.17 ns** | **0.949 ns** | **1.361 ns** | **0.0229** |     **192 B** |
| **Closed_MixedTraffic_Concurrent** | **16**          | **275.94 ns** | **6.498 ns** | **9.319 ns** | **0.0229** |     **192 B** |
| **Closed_MixedTraffic_Concurrent** | **64**          | **310.42 ns** | **2.282 ns** | **3.416 ns** | **0.0234** |     **192 B** |
