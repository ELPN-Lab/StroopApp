using CommunityToolkit.Mvvm.ComponentModel;
using StroopApp.Core;
using StroopApp.Models;
using StroopApp.Models.Calibration;
using StroopApp.Services.Navigation;
using StroopApp.ViewModels.State;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using StroopApp.ViewModels.Experiment.Participant.Common;
namespace StroopApp.ViewModels.Experiment.Participant.Stroop
{
    /// <summary>
    /// Manages Stroop test trial execution, timing, and participant input handling.
    /// Orchestrates the trial sequence (fixation → cue → stimulus → response) with validated ±8ms timing precision.
    /// </summary>
    public partial class StroopViewModel : ViewModelBase, IDisposable
    {
        /// <summary>
        /// Experiment settings provided via constructor.
        /// Initialized before ViewModel usage.
        /// </summary>
        public ExperimentSettingsViewModel Settings
        {
            get; set;
        }

        /// <summary>
        /// Current step ViewModel displayed to the participant.
        /// Its type determines which DataTemplate is rendered.
        /// Initialized during trial execution.
        /// </summary>
        [ObservableProperty]
        private object? _currentStepViewModel;

        /// <summary>
        /// Decides whether a participant answer is accepted: only before the trial deadline,
        /// measured from the opening of the window (stimulus rendered).
        /// </summary>
        private readonly ResponseWindow<string> _responseWindow = new();
        private readonly Stopwatch _wordTimer;
        /// <summary>
        /// Navigation service provided via constructor dependency injection.
        /// Guaranteed non-null during ViewModel lifecycle.
        /// </summary>
        private readonly INavigationService _participantWindowNavigationService = null!;
        private CancellationTokenSource _cancellationTokenSource = null!;
        private bool _isDisposed = false;

        public StroopViewModel(ExperimentSettingsViewModel settings, INavigationService participantWindowNavigationService)
        {
            Settings = settings;
            _participantWindowNavigationService = participantWindowNavigationService;
            _wordTimer = new Stopwatch();
            _cancellationTokenSource = new CancellationTokenSource();

            StartTrials();
        }

        /// <summary>
        /// Executes the complete trial sequence for the current block.
        /// Handles timing for fixation cross, visual cue (if enabled), stimulus presentation, and response collection.
        /// Supports cancellation and stores reaction times with trial results.
        /// </summary>
        public async void StartTrials()
        {
            try
            {
                var block = Settings.ExperimentContext.CurrentBlock
                    ?? throw new InvalidOperationException("CurrentBlock is not initialized");

                foreach (StroopTrial trial in block.TrialRecords)
                {
                    if (Settings.ExperimentContext.IsTaskStopped || _cancellationTokenSource.Token.IsCancellationRequested)
                    {
                        HandleTaskStopped();
                        return;
                    }
                    int maxReactionTime = block.GetNextMaxReactionTime();
                    trial.PresentationTime = maxReactionTime;
                    trial.CalibrationPhase = (block as CalibrationBlock)?.CurrentPhase;
                    Settings.ExperimentContext.CurrentTrial = trial;

                    CurrentStepViewModel = new FixationCrossViewModel();
                    await Task.Delay(Settings.CurrentProfile.FixationDuration, _cancellationTokenSource.Token);
                    if (Settings.ExperimentContext.IsTaskStopped || _cancellationTokenSource.Token.IsCancellationRequested)
                    {
                        HandleTaskStopped();
                        return;
                    }
                    if (Settings.CurrentProfile.HasVisualCue)
                    {
                        CurrentStepViewModel = new VisualCueControlViewModel(trial.VisualCue);
                        await Task.Delay(Settings.CurrentProfile.VisualCueDuration, _cancellationTokenSource.Token);

                        if (Settings.ExperimentContext.IsTaskStopped || _cancellationTokenSource.Token.IsCancellationRequested)
                        {
                            HandleTaskStopped();
                            return;
                        }
                    }

                    var wordViewModel = new WordControlViewModel(trial.Stimulus.Text, trial.Stimulus.Color);
                    CurrentStepViewModel = wordViewModel;

                    await Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!_isDisposed)
                        {
                            _responseWindow.Open(maxReactionTime);
                            _wordTimer.Restart();
                        }
                    }), DispatcherPriority.Render);

                    if (Settings.ExperimentContext.IsTaskStopped || _cancellationTokenSource.Token.IsCancellationRequested)
                    {
                        HandleTaskStopped();
                        return;
                    }

                    var delayTask = Task.Delay(maxReactionTime, _cancellationTokenSource.Token);
                    await Task.WhenAny(_responseWindow.ResponseTask, delayTask);

                    // The outcome comes from the elapsed time, not from which task finished first:
                    // an answer given after the deadline is rejected even if the timeout continuation ran late.
                    var response = _responseWindow.Close();

                    if (response.IsAnswered)
                    {
                        trial.GivenAnswer = response.Answer!;
                        trial.IsValidResponse = string.Equals(trial.ExpectedAnswer, response.Answer, StringComparison.OrdinalIgnoreCase);
                        trial.ReactionTime = response.ReactionTimeMs;
                        Settings.ExperimentContext.CurrentBlock.TrialTimes.Add(trial.ReactionTime);
                        Settings.ExperimentContext.ReactionPoints.Add(new ReactionTimePoint(trial.TrialNumber, trial.ReactionTime, trial.IsValidResponse));
                        CurrentStepViewModel = new FixationCrossViewModel();
                        block.RecordTrial(trial);
                    }
                    else if (!delayTask.IsCanceled)
                    {
                        trial.IsValidResponse = false;
                        Settings.ExperimentContext.CurrentBlock.TrialTimes.Add(null);
                        Settings.ExperimentContext.ReactionPoints.Add(new ReactionTimePoint(trial.TrialNumber, double.NaN, trial.IsValidResponse));
                        block.RecordTrial(trial);
                    }

                    if (Settings.ExperimentContext.IsTaskStopped || _cancellationTokenSource.Token.IsCancellationRequested)
                    {
                        HandleTaskStopped();
                        return;
                    }

                    double remaining = maxReactionTime - _wordTimer.Elapsed.TotalMilliseconds;
                    if (remaining > 0)
                        await Task.Delay((int)remaining, _cancellationTokenSource.Token);

                    _wordTimer.Stop();

                    if (block.IsFinished)
                        break;
                }

                EndBlock();
            }
            catch (OperationCanceledException)
            {
                HandleTaskStopped();
            }
        }
        public void StopTask()
        {
            Settings.ExperimentContext.IsTaskStopped = true;
            _cancellationTokenSource?.Cancel();
        }

        public void Dispose()
        {
            if (!_isDisposed)
            {
                _isDisposed = true;
                StopTask();
                _cancellationTokenSource?.Dispose();
            }
        }
        private void HandleTaskStopped()
        {
            _responseWindow.Close();
            _wordTimer.Stop();

            Settings.ExperimentContext.StopCalibrationBlock();

            if (Settings.ExperimentContext.CurrentBlock != null)
            {
                Settings.ExperimentContext.CurrentBlock.CalculateValues();
            }

            Settings.ExperimentContext.CurrentTrial = null;
            Settings.ExperimentContext.IsBlockFinished = true;
        }
        public void EndBlock()
        {
            if (Settings.ExperimentContext.CurrentBlock is null)
                return;

            if (Settings.ExperimentContext.CurrentBlock is CalibrationBlock calibrationBlock)
                Settings.ExperimentContext.TrimCalibrationBlock(calibrationBlock);

            Settings.ExperimentContext.CurrentBlock.CalculateValues();
            Settings.ExperimentContext.CurrentTrial = null;
            Settings.ExperimentContext.IsBlockFinished = true;
        }

        /// <summary>
        /// Processes keyboard input and maps keys to color responses based on current key mappings.
        /// The answer is only submitted to the response window, which rejects it after the deadline;
        /// correctness and reaction time are recorded by StartTrials once the answer is accepted.
        /// </summary>
        public void ProcessInput(Key key)
        {
            string? answer = key == Settings.KeyMappings.Stroop.Red.Key ? Settings.KeyMappings.Stroop.Red.Color
                           : key == Settings.KeyMappings.Stroop.Blue.Key ? Settings.KeyMappings.Stroop.Blue.Color
                           : key == Settings.KeyMappings.Stroop.Green.Key ? Settings.KeyMappings.Stroop.Green.Color
                           : key == Settings.KeyMappings.Stroop.Yellow.Key ? Settings.KeyMappings.Stroop. Yellow.Color
                           : null;

            if (answer != null)
                _responseWindow.TryRespond(answer);
        }
    }
}
