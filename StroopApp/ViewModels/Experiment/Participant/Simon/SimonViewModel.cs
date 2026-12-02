using CommunityToolkit.Mvvm.ComponentModel;
using StroopApp.Core;
using StroopApp.Models;
using StroopApp.Models.Simon;
using StroopApp.Services.Navigation;
using StroopApp.ViewModels.Experiment.Participant.Common;
using StroopApp.ViewModels.State;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace StroopApp.ViewModels.Experiment.Participant.Simon
{
    /// <summary>
    /// Manages Simon test trial execution, timing, and participant input handling
    /// Orchestrates the trial sequense (fixation -> cue -> stimulus -> response) with validated ±8ms timing precision.
    /// </summary>
    public partial class SimonViewModel : ViewModelBase, IDisposable
    {
        public ExperimentSettingsViewModel Settings { get; set; }

        [ObservableProperty]
        private object? _currentStepViewModel;

        /// <summary>
        /// Decides whether a participant answer is accepted: only before MaxReactionTime,
        /// measured from the opening of the window (stimulus rendered).
        /// </summary>
        private readonly ResponseWindow<SimonAnswer> _responseWindow = new();
        private readonly Stopwatch _stimulusTimer;
        private readonly INavigationService _participantWindowNavigationService = null!;
        private CancellationTokenSource _cancellationTokenSource = null!;
        private bool _isDisposed = false;

        public SimonViewModel(
            ExperimentSettingsViewModel settings,
            INavigationService participantWindowNavigationService)
        {
            Settings = settings;
            _participantWindowNavigationService = participantWindowNavigationService;
            _stimulusTimer = new Stopwatch();
            _cancellationTokenSource = new CancellationTokenSource();
            StartTrials();
        }

        public async void StartTrials()
        {
            try
            {
                if (Settings.ExperimentContext.CurrentBlock is null)
                {
                    throw new InvalidOperationException("CurrentBlock is not initialized");
                }

                var profile = (SimonProfile)Settings.CurrentProfile;

                foreach (SimonTrial trial in Settings.ExperimentContext.CurrentBlock.TrialRecords)
                {
                    if (Settings.ExperimentContext.IsTaskStopped || _cancellationTokenSource.Token.IsCancellationRequested)
                    {
                        HandleTaskStopped();
                        return;
                    }
                    Settings.ExperimentContext.CurrentTrial = trial;

                    CurrentStepViewModel = new FixationCrossViewModel();
                    await Task.Delay(Settings.CurrentProfile.FixationDuration, _cancellationTokenSource.Token);

                    if (Settings.ExperimentContext.IsTaskStopped || _cancellationTokenSource.Token.IsCancellationRequested)
                    {
                        HandleTaskStopped();
                        return;
                    }

                    var cueShape = trial.IsReversedMapping ? profile.ReversedShape : profile.StandardShape;
                    if (profile.ReversalCuePresentation == ReversalCuePresentation.Before)
                    {
                        CurrentStepViewModel = new SimonPrimeViewModel(cueShape);
                        await Task.Delay(Settings.CurrentProfile.VisualCueDuration, _cancellationTokenSource.Token);

                        if (Settings.ExperimentContext.IsTaskStopped || _cancellationTokenSource.Token.IsCancellationRequested)
                        {
                            HandleTaskStopped();
                            return;
                        }
                    }

                    CurrentStepViewModel = new SimonStimulusViewModel(trial.Stimulus.Position, trial.Stimulus.Color,trial.Stimulus.Shape
                        , profile.ReversalCuePresentation == ReversalCuePresentation.Around ? cueShape : null);

                    await Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!_isDisposed)
                        {
                            _responseWindow.Open(Settings.CurrentProfile.MaxReactionTime);
                            _stimulusTimer.Restart();
                        }
                    }), DispatcherPriority.Render);

                    if (Settings.ExperimentContext.IsTaskStopped || _cancellationTokenSource.Token.IsCancellationRequested)
                    {
                        HandleTaskStopped(); return;
                    }

                    var delayTask = Task.Delay(Settings.CurrentProfile.MaxReactionTime, _cancellationTokenSource.Token);
                    await Task.WhenAny(_responseWindow.ResponseTask, delayTask);

                    // The outcome comes from the elapsed time, not from which task finished first:
                    // an answer given after the deadline is rejected even if the timeout continuation ran late.
                    var response = _responseWindow.Close();

                    if (response.IsAnswered)
                    {
                        trial.GivenAnswer = response.Answer;
                        trial.ReactionTime = response.ReactionTimeMs;
                        EvaluateTrial(trial);
                        Settings.ExperimentContext.CurrentBlock.TrialTimes.Add(trial.ReactionTime);
                        Settings.ExperimentContext.ReactionPoints.Add(new ReactionTimePoint(trial.TrialNumber, trial.ReactionTime, trial.IsValidResponse));
                        CurrentStepViewModel = new FixationCrossViewModel();
                    }

                    else if (!delayTask.IsCanceled)
                    {
                        if (trial.ExpectedAnswer == SimonAnswer.NoGo)
                        {
                            trial.GivenAnswer = SimonAnswer.NoGo;
                        }
                        EvaluateTrial(trial);
                        Settings.ExperimentContext.CurrentBlock.TrialTimes.Add(trial.ReactionTime);
                        Settings.ExperimentContext.ReactionPoints.Add(new ReactionTimePoint(trial.TrialNumber, double.NaN, trial.IsValidResponse));
                    }
                    if (Settings.ExperimentContext.IsTaskStopped || _cancellationTokenSource.Token.IsCancellationRequested)
                    {
                        HandleTaskStopped();
                        return;
                    }

                    double remaining = Settings.CurrentProfile.MaxReactionTime - _stimulusTimer.Elapsed.TotalMilliseconds;
                    if (remaining > 0)
                        await Task.Delay((int)remaining, _cancellationTokenSource.Token);

                    _stimulusTimer.Stop();
                }

                EndBlock();
            }
            catch (OperationCanceledException)
            {
                HandleTaskStopped();
            }
        }

        public void ProcessInput(Key key)
        {
            SimonAnswer? answer = MapKeyToAnswer(key);

            if (answer is SimonAnswer simonAnswer)
                _responseWindow.TryRespond(simonAnswer);
        }

        private SimonAnswer? MapKeyToAnswer(Key key)
        {
            var simonMappings = Settings.KeyMappings.Simon; 
            return Settings.CurrentProfile is SimonProfile { AnswerMode: SimonAnswerMode.GoNoGo }
                ? (key == simonMappings.Left.Key ? SimonAnswer.Go : null) :
                key == simonMappings.Left.Key ? SimonAnswer.Left :
                key == simonMappings.Right.Key ? SimonAnswer.Right :
                null;
        }

        private void EvaluateTrial(SimonTrial trial)
        {
            trial.IsValidResponse = trial.GivenAnswer == SimonAnswer.None 
                ?  false : trial.ExpectedAnswer == trial.GivenAnswer;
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
            _stimulusTimer.Stop();

            if (Settings.ExperimentContext.CurrentBlock != null)
                Settings.ExperimentContext.CurrentBlock.CalculateValues();

            Settings.ExperimentContext.CurrentTrial = null;
            Settings.ExperimentContext.IsBlockFinished = true;
        }

        public void EndBlock()
        {
            if (Settings.ExperimentContext.CurrentBlock is null)
                return;

            Settings.ExperimentContext.CurrentBlock.CalculateValues();
            Settings.ExperimentContext.CurrentTrial = null;
            Settings.ExperimentContext.IsBlockFinished = true;
        }
    }
}
