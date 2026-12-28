using NUnit.Framework;

// Fixtures run side by side; the tests of one fixture still run one after another.
[assembly: Parallelizable(ParallelScope.Fixtures)]
