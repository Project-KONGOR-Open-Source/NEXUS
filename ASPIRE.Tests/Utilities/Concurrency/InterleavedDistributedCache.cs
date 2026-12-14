namespace ASPIRE.Tests.Utilities.Concurrency;

/// <summary>
///     Wraps a distributed cache, so that a test can land a write of its own right after a chosen read by the code under test, which is where a concurrent client's write races that code.
/// </summary>
public class InterleavedDistributedCache : DispatchProxy
{
    private IDatabase DistributedCache { get; set; } = null!;

    private Func<MethodInfo, object?[]?, bool> IsChosenRead { get; set; } = null!;

    private Func<IDatabase, Task> Write { get; set; } = null!;

    private int Written;

    /// <summary>
    ///     The definition of <see cref="WriteAfterRead"/>, which is made for the result type of each chosen read.
    /// </summary>
    private static readonly MethodInfo WriteAfterReadDefinition = typeof(InterleavedDistributedCache).GetMethod(nameof(WriteAfterRead), BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new MissingMethodException(nameof(InterleavedDistributedCache), nameof(WriteAfterRead));

    /// <summary>
    ///     Wraps the distributed cache, so that the write runs once, right after the first read for which the predicate holds, and before that read's result reaches the code under test.
    /// </summary>
    public static IDatabase Wrap(IDatabase distributedCache, Func<MethodInfo, object?[]?, bool> isChosenRead, Func<IDatabase, Task> write)
    {
        IDatabase wrapped = Create<IDatabase, InterleavedDistributedCache>();

        InterleavedDistributedCache interleaved = (InterleavedDistributedCache) (object) wrapped;

        interleaved.DistributedCache = distributedCache;
        interleaved.IsChosenRead = isChosenRead;
        interleaved.Write = write;

        return wrapped;
    }

    /// <summary>
    ///     Determines whether the call is a read of the hash at the key, by any of the hash read commands.
    /// </summary>
    public static bool IsHashRead(MethodInfo method, object?[]? arguments, string key)
        => method.Name is nameof(IDatabase.HashGetAsync) or nameof(IDatabase.HashGetAllAsync) && arguments?.FirstOrDefault() is RedisKey readKey && readKey == key;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);

        object? result = targetMethod.Invoke(DistributedCache, args);

        if (targetMethod.ReturnType.IsGenericType is false || targetMethod.ReturnType.GetGenericTypeDefinition() != typeof(Task<>))
            return result;

        if (IsChosenRead(targetMethod, args) is false || Interlocked.Exchange(ref Written, 1) is 1)
            return result;

        MethodInfo writeAfterRead = WriteAfterReadDefinition.MakeGenericMethod(targetMethod.ReturnType.GetGenericArguments().Single());

        return writeAfterRead.Invoke(this, [result]);
    }

    private async Task<TResult> WriteAfterRead<TResult>(Task<TResult> read)
    {
        TResult value = await read;

        await Write(DistributedCache);

        return value;
    }
}
