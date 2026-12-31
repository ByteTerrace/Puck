# Decimals before and after their swap

Steam Machine, Zen 4, thread 4, 2026-12-30. Before: b8fecd3ce0. After: 47f71662f2. Each side with the compiler of its own commit, three runs in turns with
the seeds 1, 2 and 3 of `puckc measure src/std/text/decimals.puck --json`. The first is before, the second after:

```
cycles a call, and what takes less                                                         the first  the second                  chance
Decimals.written usual every_size, waiting                                                    185.90       69.24     -62.7 %   < 0.001 %  the second
Decimals.written usual every_size                                                             182.96       65.97     -63.9 %   < 0.001 %  the second
Decimals.bits_text usual narrow                                                               173.12      128.26     -25.9 %   < 0.001 %  the second
Decimals.fixed64_of usual few_digits                                                           38.47       20.61     -46.4 %   < 0.001 %  the second
Decimals.written usual unit_range, waiting                                                    127.35       54.67     -57.0 %   < 0.001 %  the second
Decimals.fixed64_of usual many_digits                                                          42.62       20.58     -51.7 %   < 0.001 %  the second
Decimals.written usual unit_range                                                             123.62       54.05     -56.2 %   < 0.001 %  the second
Decimals.bits_text usual narrow, waiting                                                      178.01      132.04     -25.8 %   < 0.001 %  the second
Decimals.bits_text usual unit_range                                                           222.15      144.55     -34.9 %   < 0.001 %  the second
Decimals.bits_text usual unit_range, waiting                                                  227.59      147.95     -34.9 %   < 0.001 %  the second
Decimals.float32_text usual                                                                   174.02      128.52     -26.1 %   < 0.001 %  the second
Decimals.bits_text usual every_size                                                           269.22      160.54     -40.3 %   < 0.001 %  the second
Decimals.fixed64_of usual many_digits, waiting                                                 52.94       37.06     -30.0 %   < 0.001 %  the second
Decimals.bits_text usual every_size, waiting                                                  275.21      164.60     -40.1 %   < 0.001 %  the second
Decimals.float32_text usual, waiting                                                          174.25      127.44     -26.8 %   < 0.001 %  the second
Decimals.whole_of usual                                                                       171.68       29.89     -82.5 %   < 0.001 %  the second
Decimals.whole_of usual, waiting                                                              187.55       34.17     -81.7 %   < 0.001 %  the second
Decimals.fixed64_of usual few_digits, waiting                                                  50.88       37.13     -27.0 %   < 0.001 %  the second
Decimals.unit64_of usual                                                                       46.78       22.59     -51.7 %   < 0.001 %  the second
Decimals.unit64_of usual, waiting                                                              59.82       39.89     -33.3 %   < 0.001 %  the second
Decimals.shortest_of usual unit_range                                                          90.11       83.03      -7.8 %   < 0.001 %  the second
Decimals.shortest_of usual unit_range, waiting                                                 96.45       90.82      -5.8 %     0.004 %  the second
Decimals.shortest_of usual every_size                                                          96.86       88.84      -8.2 %     0.017 %  the second
Decimals.shortest_of usual every_size, waiting                                                103.96       96.92      -6.7 %     0.085 %  the second

34 questions, each with a number for either side in 3 runs. The first takes less in 0 and the second in 24.
0 differ by less than 0.9 cycles or a hundredth, and for 10 it can be chance.
Of those that differ no more than 5 in 100 are chance, in the mean.
```

Not in the list, since what differs can be chance: all rows of `Decimals.read` and `Decimals.bits_of`. No row takes longer. The rows of each run are in [decimals](decimals).
