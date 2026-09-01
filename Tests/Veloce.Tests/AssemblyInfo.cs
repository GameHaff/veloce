using Xunit;

// Disable parallel test execution to prevent WPF STA Dispatcher deadlocks
[assembly: CollectionBehavior(DisableTestParallelization = true, MaxParallelThreads = 1)]
