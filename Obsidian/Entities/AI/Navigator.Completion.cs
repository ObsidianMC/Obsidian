using Obsidian.API.AI;
using Obsidian.Plugins;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks.Sources;

namespace Obsidian.Entities.AI;

public partial class Navigator
{
    private readonly Lock completionGate = new();
    private readonly MoveCompletion reusableCompletion = new();
    private MoveCompletion? activeMove;
    private MoveCompletion? firstCompletion;
    private MoveCompletion? lastCompletion;
    private bool ticking;
    private int tokenCancelled;

    public ValueTask<NavigationStatus> MoveToAsync(
        VectorD target,
        float speed = 1,
        int reach = 1,
        CancellationToken cancellationToken = default)
    {
        ValidateSpeed(speed);
        var plugin = PluginCall.CurrentPlugin;
        if (plugin?.IsClosing == true || cancellationToken.IsCancellationRequested)
            return new ValueTask<NavigationStatus>(NavigationStatus.Cancelled);

        var request = PrepareMove(target, reach, exactReach: true);
        MoveCompletion completion;
        ValueTask<NavigationStatus> result;
        lock (completionGate)
        {
            // Checked again under the gate unload cancels under, before clearing the stop it may have left pending.
            // A request cancelled meanwhile leaves the current move alone. A mob that died keeps the path it had.
            if (plugin?.IsClosing == true || cancellationToken.IsCancellationRequested || owner.IsRemoved
                || !owner.Alive || !ReferenceEquals(request.Level, owner.Level))
                return new ValueTask<NavigationStatus>(NavigationStatus.Cancelled);

            CancelMoveLocked();
            completion = reusableCompletion;
            if (!completion.TryBegin(this, plugin?.LoadContext, out result))
            {
                // Keep an earlier unconsumed ValueTask valid instead of resetting its source.
                completion = new MoveCompletion();
                completion.TryBegin(this, plugin?.LoadContext, out result);
            }

            activeMove = completion;
            ApplyMove(request, target, reach, keepPathOnFailure: false, speed: speed, exactReach: true);
            if (Status is NavigationStatus.NoPath or NavigationStatus.Reached or NavigationStatus.Partial)
                FinishMoveLocked(Status);
        }

        completion.RegisterCancellation(cancellationToken);
        CompleteTick();
        return result;
    }

    // Called by Mob after Tick returns: even an inline await cannot re-enter the navigator's tick.
    internal void CompleteTick()
    {
        MoveCompletion? completed;
        lock (completionGate)
        {
            if (ticking)
                return;

            completed = firstCompletion;
            firstCompletion = null;
            lastCompletion = null;
        }

        while (completed is not null)
        {
            var next = completed.Next;
            completed.Next = null;
            completed.Complete();
            completed = next;
        }
    }

    private void CancelMoveLocked()
    {
        tokenCancelled = 0;
        FinishMoveLocked(NavigationStatus.Cancelled);
    }

    private void FinishMoveLocked(NavigationStatus status)
    {
        if (activeMove is not MoveCompletion completion)
            return;

        activeMove = null;
        EnqueueCompletion(completion, status);
    }

    private void EnqueueCompletion(MoveCompletion completion, NavigationStatus status)
    {
        completion.Result = status;
        if (lastCompletion is null)
            firstCompletion = completion;
        else
            lastCompletion.Next = completion;
        lastCompletion = completion;
    }

    private void CancelFromToken(MoveCompletion completion)
    {
        lock (completionGate)
        {
            if (!ReferenceEquals(activeMove, completion))
                return;

            // Tokens can fire on another thread. Only the next navigation tick changes following state.
            requestVersion++;
            tokenCancelled = 1;
            activeMove = null;
            EnqueueCompletion(completion, NavigationStatus.Cancelled);
        }

        CompleteTick();
    }

    internal void ReleasePendingMove(AssemblyLoadContext context)
    {
        lock (completionGate)
        {
            if (activeMove?.BelongsTo(context) != true)
                return;

            // Safe before draining plugin calls, including paused navigation: cancel the await immediately,
            // and let the tick stop following. Unknown owners are conservatively cancelled on any unload.
            requestVersion++;
            tokenCancelled = 1;
            FinishMoveLocked(NavigationStatus.Cancelled);
        }

        CompleteTick();
    }

    // The only plugin references are the owner and the core's await continuation. Completing clears the owner;
    // consuming resets the core, releasing its continuation and execution context before the source is reused.
    private sealed class MoveCompletion : IValueTaskSource<NavigationStatus>
    {
        private readonly Lock gate = new();
        private ManualResetValueTaskSourceCore<NavigationStatus> core = new()
        {
            RunContinuationsAsynchronously = true
        };
        private bool available = true;
        private bool completed;
        private Navigator? navigation;
        private AssemblyLoadContext? owner;
        private CancellationTokenRegistration registration;

        internal MoveCompletion? Next { get; set; }
        internal NavigationStatus Result { get; set; }

        internal bool TryBegin(
            Navigator navigation,
            AssemblyLoadContext? owner,
            out ValueTask<NavigationStatus> result)
        {
            lock (gate)
            {
                result = default;
                if (!available)
                    return false;

                available = false;
                completed = false;
                this.navigation = navigation;
                this.owner = owner;
                result = new ValueTask<NavigationStatus>(this, core.Version);
                return true;
            }
        }

        internal bool BelongsTo(AssemblyLoadContext context)
        {
            lock (gate)
                return owner is null || owner == context;
        }

        internal void RegisterCancellation(CancellationToken token)
        {
            if (!token.CanBeCanceled)
                return;

            var registered = token.UnsafeRegister(static state =>
            {
                var source = (MoveCompletion)state!;
                Navigator? navigator;
                lock (source.gate)
                    navigator = source.navigation;

                navigator?.CancelFromToken(source);
            }, this);

            lock (gate)
            {
                if (!completed && !available)
                {
                    registration = registered;
                    return;
                }
            }

            registered.Dispose();
        }

        internal void Complete()
        {
            CancellationTokenRegistration registered;
            lock (gate)
            {
                registered = registration;
                registration = default;
                completed = true;
                owner = null;
                navigation = null;
            }

            // Wait out a racing token callback before consumption can make this source available again.
            registered.Dispose();

            lock (gate)
            {
                // The core only queues continuations here; plugin code is never called under this lock.
                core.SetResult(Result);
            }
        }

        public NavigationStatus GetResult(short token)
        {
            lock (gate)
            {
                if (token != core.Version || !completed)
                    throw new InvalidOperationException("Await a navigation ValueTask exactly once, after completion.");

                var result = core.GetResult(token);
                core.Reset();
                owner = null;
                available = true;
                return result;
            }
        }

        public ValueTaskSourceStatus GetStatus(short token)
        {
            lock (gate)
                return core.GetStatus(token);
        }

        public void OnCompleted(
            Action<object?> continuation,
            object? state,
            short token,
            ValueTaskSourceOnCompletedFlags flags)
        {
            lock (gate)
            {
                // A plugin's custom scheduler must not trap a cancellation continuation during unload.
                var completionFlags = flags & ~ValueTaskSourceOnCompletedFlags.UseSchedulingContext;
                core.OnCompleted(continuation, state, token, completionFlags);
            }
        }
    }
}
