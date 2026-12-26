namespace StroopApp.ViewModels.Experiment.Participant.Common
{
    /// <summary>
    /// Final outcome of a response window.
    /// </summary>
    /// <typeparam name="TAnswer">Type of the answer given by the participant.</typeparam>
    /// <param name="IsAnswered">True when an answer was accepted before the deadline.</param>
    /// <param name="Answer">The accepted answer, or the default value on timeout.</param>
    /// <param name="ReactionTimeMs">Time between the opening of the window and the accepted answer, in milliseconds. NaN on timeout.</param>
    public readonly record struct ResponseResult<TAnswer>(bool IsAnswered, TAnswer? Answer, double ReactionTimeMs)
    {
        /// <summary>
        /// Outcome of a window that closed without an accepted answer.
        /// </summary>
        public static ResponseResult<TAnswer> Timeout => new(false, default, double.NaN);
    }

    /// <summary>
    /// Decides whether a participant answer is valid for one trial.
    /// The decision rests on the elapsed time, measured from the instant the window is opened with the
    /// same clock that produces the reaction time, and not on which of the input or the timeout
    /// continuation happens to run first. An answer whose elapsed time exceeds the deadline is never accepted.
    /// No WPF dependency: the clock is injected so the deadline can be tested deterministically.
    /// </summary>
    /// <typeparam name="TAnswer">Type of the answer given by the participant.</typeparam>
    public sealed class ResponseWindow<TAnswer>
    {
        private readonly TimeProvider _timeProvider;
        private readonly object _gate = new();
        private TaskCompletionSource<bool>? _signal;
        private long _openedAt;
        private double _deadlineMs;
        private bool _isOpen;
        private ResponseResult<TAnswer> _result = ResponseResult<TAnswer>.Timeout;

        /// <param name="timeProvider">
        /// Clock used to measure the reaction time. Defaults to <see cref="TimeProvider.System"/>,
        /// which reads the same high-resolution counter as <see cref="System.Diagnostics.Stopwatch"/>.
        /// </param>
        public ResponseWindow(TimeProvider? timeProvider = null)
        {
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        /// <summary>
        /// True between <see cref="Open"/> and <see cref="Close"/>, as long as no answer was accepted.
        /// </summary>
        public bool IsOpen
        {
            get
            {
                lock (_gate)
                    return _isOpen;
            }
        }

        /// <summary>
        /// Task completed as soon as an answer is accepted. It never completes on timeout:
        /// combine it with a delay and call <see cref="Close"/> to get the final outcome.
        /// </summary>
        /// <exception cref="InvalidOperationException">The window was never opened.</exception>
        public Task ResponseTask
        {
            get
            {
                lock (_gate)
                    return _signal?.Task ?? throw new InvalidOperationException("The response window was never opened.");
            }
        }

        /// <summary>
        /// Opens a new window and starts the clock. Replaces any previous window.
        /// </summary>
        /// <param name="deadlineMs">Maximum elapsed time, in milliseconds, for an answer to be accepted.</param>
        public void Open(double deadlineMs)
        {
            lock (_gate)
            {
                _deadlineMs = deadlineMs;
                _result = ResponseResult<TAnswer>.Timeout;
                _signal = new TaskCompletionSource<bool>();
                _isOpen = true;
                _openedAt = _timeProvider.GetTimestamp();
            }
        }

        /// <summary>
        /// Submits an answer. It is accepted only while the window is open, when no answer was accepted yet,
        /// and when the elapsed time does not exceed the deadline. A rejected answer leaves the window untouched.
        /// </summary>
        /// <returns>True when the answer was accepted.</returns>
        public bool TryRespond(TAnswer answer)
        {
            TaskCompletionSource<bool> signal;
            lock (_gate)
            {
                if (!_isOpen)
                    return false;

                double elapsedMs = _timeProvider.GetElapsedTime(_openedAt).TotalMilliseconds;
                if (elapsedMs > _deadlineMs)
                    return false;

                _result = new ResponseResult<TAnswer>(true, answer, elapsedMs);
                _isOpen = false;
                signal = _signal!;
            }

            // Completed outside the lock: continuations may run synchronously.
            signal.TrySetResult(true);
            return true;
        }

        /// <summary>
        /// Closes the window and returns its final outcome. Any later answer is ignored.
        /// Calling it again returns the same outcome.
        /// </summary>
        public ResponseResult<TAnswer> Close()
        {
            lock (_gate)
            {
                _isOpen = false;
                return _result;
            }
        }
    }
}
