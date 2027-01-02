using FlaxEngine;
using OIDDA.Data;
using System;
using System.Collections.Generic;

namespace OIDDA;

/// <summary>
/// Represents an abstract base class for an ORS (OIDDA Receiver Sender) agent, providing methods for connecting, disconnecting, and exchanging values with an ORS system.
/// </summary>
/// <remarks>This class defines the core contract for interacting with ORS agents, including connection management and value transmission. 
/// Derived classes should implement the abstract connection methods to provide specific ORS agent behaviors. 
/// Thread safety and connection state management are the responsibility of the implementing class.</remarks>
public abstract class ORSAgent
{
    #region DDA API methods

    public abstract void ConnectORSAgent(string AgentName);

    public abstract void ConnectORSAgent(ORSType type);

    public abstract void DisconnectORSAgent();

    public abstract void DisconnectORSAgent(ORSType type);

    public abstract bool TryReceiverValue<T>(string nameValue, out T result);

    public abstract bool TryReceiverValue<T>(out T result);

    public abstract T ReceiverValue<T>(string nameValue);

    public abstract T ReceiverValue<T>();

    public abstract T QuickReceiver<T>(string NameValue);

    public abstract bool TrySenderValue(string nameValue, object senderValue);

    public abstract bool TrySenderValue(object senderValue);

    public abstract void SenderValue(string nameValue, object senderValue);

    public abstract void SenderValue(object senderValue);

    public abstract void QuickSender(string nameValue, object senderValue);

    #endregion

    #region  Director API methods
    public abstract void AddDirectorIntensity(float amount, string reason = "");
    #endregion

    #region Player profiling API methods
    public abstract float GetStyleScore(PlayerStyle style);

    public abstract float GetStyleConfidence(PlayerStyle style);

    public abstract bool IsStyle(PlayerStyle style);

    public abstract IReadOnlyList<PlayerStyle> DominantStyles { get; }

    public abstract event Action<PlayerStyle, bool> OnStyleChanged;
    #endregion

    #region Adaptive learning API methods
    public abstract int DecisionCount { get; }

    public abstract void GetDecisionHistory(List<DecisionRecord> result);

    public abstract int EvaluationCount { get; }

    public abstract void GetEvaluationHistory(List<DecisionEvaluation> result);

    public abstract event Action<DecisionEvaluation> OnDecisionEvaluated;

    public abstract void GetRuleTrust(List<RuleTrust> result);
    #endregion

    #region Player Experience Model API methods
    public abstract PlayerExperience Experience { get; }

    public abstract float GetExperience(ExperienceDimension dimension);

    public abstract float GetExperienceConfidence(ExperienceDimension dimension);

    public abstract void ReportFailure(string reason = "");

    public abstract void ReportSuccess(string reason = "");
    #endregion

    // Virtual, not abstract: agents written before these methods existed keep compiling.
    #region Skill estimate API methods
    public virtual void ReportAttempt(bool success, float? difficulty = null) { }

    public virtual void BeginAttempt(string challengeId) { }

    public virtual void EndAttempt(string challengeId, bool success) { }

    public virtual void CancelAttempt(string challengeId) { }
    #endregion

    #region Combat and forecast API methods
    public virtual void ReportCombat() { }

    public virtual bool TryGetShortfallRisk(string variableName, out float risk) { risk = 0f; return false; }
    #endregion

    #region Holdout API methods
    public virtual void GetHoldoutEffects(List<HoldoutEffect> result) => result?.Clear();

    public virtual void GetHoldoutCases(List<HoldoutCase> result) => result?.Clear();
    #endregion

    #region Saved learning API methods
    public virtual string ExportLearningState() => null;

    public virtual bool ImportLearningState(string state) => false;

    public virtual string ExportLearningState(string secret) => null;

    public virtual bool ImportLearningState(string state, string secret) => false;

    public virtual void ClearLearningState() { }
    #endregion
}

/// <summary>
///  OIDDA Receiver Sender Agent
/// </summary>
[Category(name: "OIDDA")]
public class ORS : ORSAgent
{
    public static ORS Instance = new();

    private static OIDDAManager _oiddaManager => OIDDAPlugin.Instance?.Manager;

    #region DDA API methods

    private string ORSID, ORSName;
    private bool CanReceiveDynamic() => HasGlobals && IsDynamicConnected && _oiddaManager.VerifyIsReceiver(ORSID);
    private bool CanSendDynamic() => HasGlobals && IsDynamicConnected && _oiddaManager.VerifyIsSender(ORSID);
    private bool CanReceiveStatic() => HasGlobals && IsStaticConnected && _oiddaManager.VerifyIsStaticReceiver(ORSName);
    private bool CanSendStatic() => HasGlobals && IsStaticConnected && _oiddaManager.VerifyIsStaticSender(ORSName);

    private static bool HasGlobals => _oiddaManager && _oiddaManager.HasGlobals;
    private bool IsDynamicConnected => _oiddaManager && !string.IsNullOrEmpty(ORSID) && _oiddaManager.ORSIsConnected(ORSID);
    private bool IsStaticConnected => _oiddaManager && !string.IsNullOrEmpty(ORSName) && _oiddaManager.StaticORSIsConnected(ORSName);

    public bool IsConnected => IsDynamicConnected || IsStaticConnected;

    /// <summary>
    /// Initializes the ORS agent connection using the specified script and agent type (Static ORS Agent).
    /// </summary>
    /// <param name="AgentName">The script instance that defines the connection parameters and logic for the ORS agent.</param>
    public override void ConnectORSAgent(string AgentName)
    {
        if (!_oiddaManager) return;
        _oiddaManager.Connect(ORSName = AgentName);
    }

    /// <summary>
    /// Initializes the ORS agent connection using the specified ORS type (Dynamic ORS Agent).
    /// </summary>
    /// <param name="type">The ORS type to use for the agent connection. Determines the configuration and behavior of the agent.</param>
    public override void ConnectORSAgent(ORSType type)
    {
        if (!_oiddaManager) return;

        // Reconnecting must not leave the previous dynamic agent registered.
        if (!string.IsNullOrEmpty(ORSID)) _oiddaManager.Disconnect(ORSID, type);

        _oiddaManager.Connect(ORSID = ORSUtils.GeneratedID, new IORSAgentD
        {
            ORSType = type
        });
    }

    /// <summary>
    ///  Disconnects the specified ORS agent represented by the provided script (Static ORS Agent).
    /// </summary>
    public override void DisconnectORSAgent()
    {
        if (!_oiddaManager) return;
        _oiddaManager.Disconnect(ORSName);
    }

    /// <summary>
    /// Disconnects the ORS agent from the current session (Dynamic ORS Agent).
    /// </summary>
    /// /// <param name="type">The type of ORS agent to connect to. Specifies the agent category or behavior.</param>
    public override void DisconnectORSAgent(ORSType type)
    {
        if (!_oiddaManager) return;
        _oiddaManager.Disconnect(ORSID, type);
    }

    public override bool TryReceiverValue<T>(string nameValue, out T result)
    {
        if (!_oiddaManager || !CanReceiveDynamic()) 
        {
            result = default; return false; 
        }
        result = _oiddaManager.GetGlobal<T>(nameValue); return true;
    }

    public override bool TryReceiverValue<T>(out T result)
    {
        if (!_oiddaManager || !CanReceiveStatic()) 
        {
            result = default; return false; 
        }
        result = _oiddaManager.GetStaticGlobal<T>(ORSName); return true;
    }

    public override T QuickReceiver<T>(string NameValue)
    {
        return _oiddaManager ? _oiddaManager.QuickReceiver<T>(NameValue) : default(T);
    }

    public override T ReceiverValue<T>()
    {
        TryReceiverValue(out T result);
        return result;
    }

    public override T ReceiverValue<T>(string nameValue)
    {
        TryReceiverValue(nameValue, out T result);
        return result;
    }

    public override bool TrySenderValue(string nameValue, object senderValue)
    {
        if (!_oiddaManager || !CanSendDynamic()) return false;
        _oiddaManager.SetGlobal(nameValue, senderValue);
        return true;
    }

    public override bool TrySenderValue(object senderValue)
    {
        if (!_oiddaManager || !CanSendStatic()) return false;
        _oiddaManager.SetStaticGlobal(ORSName, senderValue);
        return true;
    }

    public override void SenderValue(string nameValue, object senderValue) => TrySenderValue(nameValue, senderValue);

    public override void SenderValue(object senderValue) => TrySenderValue(senderValue);

    /// <summary>
    /// Writes a value straight into the gameplay globals without triggering a new OIDDA analysis.
    /// Used by rule application and smoothing, which run inside an analysis cycle.
    /// </summary>
    internal void WriteValue(string nameValue, object value)
    {
        var manager = _oiddaManager;
        if (!manager) return;
        manager.WriteGlobal(nameValue, value);
    }

    public override void QuickSender(string nameValue, object senderValue)
    {
        if (!_oiddaManager) return;
        _oiddaManager.QuickSender(nameValue, senderValue);
    }

    #endregion

    #region  Director API methods

    /// <summary>
    /// Adds the specified amount of pacing intensity to the pacing director, optionally providing a reason for the adjustment.
    /// </summary>
    /// <param name="amount">The amount of pacing intensity to add. Positive values increase pacing intensity.</param>
    /// <param name="reason">An optional description of the reason for the intensity adjustment. This value may be used for logging or debugging purposes.</param>
    public override void AddDirectorIntensity(float amount, string reason = "")
    {
        if (!_oiddaManager) return;
        _oiddaManager.AddDirectorIntensity(amount, reason);
    }

    /// <summary>
    /// Reports that the player is in a fight now. Call it again while the fight goes on (for example at each hit, or while an enemy has a target):
    /// the intensity does not decay until <c>CombatHoldSeconds</c> after the last call. Does nothing while that is 0 (the default), or without a Director.
    /// </summary>
    public override void ReportCombat()
    {
        if (!_oiddaManager) return;
        _oiddaManager.ReportCombat();
    }

    /// <summary>
    /// How likely (0-1) a resource of <c>OIDDAConfig.Forecasts</c> is to run out within its horizon, if the player goes on losing it as now.
    /// </summary>
    /// <returns><see langword="false"/>, with a risk of 0, while it is not known: no manager, forecasts off, no forecast of that variable, or not watched long enough.</returns>
    public override bool TryGetShortfallRisk(string variableName, out float risk)
    {
        risk = 0f;
        return _oiddaManager && _oiddaManager.TryGetShortfallRisk(variableName, out risk);
    }

    /// <summary>
    /// Gets a value indicating whether an encounter should be spawned based on the current pacing settings.
    /// </summary>
    /// <remarks>If pacing is enabled, this property reflects the recommendation of the pacing director. If pacing is disabled, it always returns <see langword="true"/>.</remarks>
    public bool IsShouldSpawnEncounter => (_oiddaManager) ? _oiddaManager.IsShouldSpawnEncounter : false;
    /// <summary>
    ///  Gets a value indicating if the game is in a flow state.
    /// </summary>
    public bool IsInFlowState => (_oiddaManager) ? _oiddaManager.IsInFlowState : false;
    /// <summary>
    /// Gets the current pacing state of the director.
    /// </summary>
    public DirectorState CurrentState => (_oiddaManager) ? _oiddaManager.DirectorState : DirectorState.Build;
    /// <summary>
    /// Gets the current intensity level of the game loop.
    /// </summary>
    public float CurrentIntensity => (_oiddaManager) ? _oiddaManager.Intensity : 0.0f;
    /// <summary>
    /// Gets the current stress level of the player as determined by the Pacing Director.
    /// </summary>
    public float CurrentStress => (_oiddaManager) ? _oiddaManager.PlayerStress : 0.0f;
    /// <summary>
    /// Gets the current fatigue level of the player.
    /// </summary>
    public float CurrentFatigue => (_oiddaManager) ? _oiddaManager.PlayerFatigue : 0.0f;

    #endregion

    #region Player profiling API methods

    /// <summary>
    /// Gets the score (0-1) of a play style. Styles are independent: several can be high at once. 0 without a manager or with profiling off.
    /// </summary>
    public override float GetStyleScore(PlayerStyle style) => (_oiddaManager) ? _oiddaManager.GetStyleScore(style) : 0f;

    /// <summary>
    /// Gets how much the score of a play style can be trusted (0-1). 0 without a manager or with profiling off.
    /// </summary>
    public override float GetStyleConfidence(PlayerStyle style) => (_oiddaManager) ? _oiddaManager.GetStyleConfidence(style) : 0f;

    /// <summary>
    /// Gets a value indicating whether both the score and the confidence of the style are over their thresholds.
    /// </summary>
    public override bool IsStyle(PlayerStyle style) => (_oiddaManager) && _oiddaManager.IsStyle(style);

    /// <summary>
    /// Gets the styles that count as the player's, best score first. The list is reused: copy it to keep it.
    /// </summary>
    public override IReadOnlyList<PlayerStyle> DominantStyles => (_oiddaManager) ? _oiddaManager.DominantStyles : Array.Empty<PlayerStyle>();

    private static bool _warnedStyleEvent;

    /// <summary>
    /// Raised when a style starts (true) or stops (false) counting as the player's style.
    /// </summary>
    /// <remarks>It is the manager's event: subscribe once the scene with the OIDDAManager is loaded, and again after a scene change that replaces the manager.</remarks>
    public override event Action<PlayerStyle, bool> OnStyleChanged
    {
        add
        {
            if (_oiddaManager) { _oiddaManager.OnStyleChanged += value; return; }

            if (_warnedStyleEvent) return;
            _warnedStyleEvent = true;
            Debug.LogWarning("[OIDDA] ORS.OnStyleChanged: there is no OIDDAManager in the scene yet, so the subscription was ignored. Subscribe after the scene has loaded.");
        }
        remove
        {
            if (_oiddaManager) _oiddaManager.OnStyleChanged -= value;
        }
    }

    #endregion

    #region Adaptive learning API methods

    /// <summary>
    /// Gets the number of DDA decisions in the log. 0 without a manager or with adaptive learning off.
    /// </summary>
    public override int DecisionCount => (_oiddaManager) ? _oiddaManager.DecisionCount : 0;

    /// <summary>
    /// Replaces the content of <paramref name="result"/> with the logged DDA decisions, oldest first (one entry for each rule that fired).
    /// Empty without a manager or with adaptive learning off.
    /// </summary>
    public override void GetDecisionHistory(List<DecisionRecord> result)
    {
        if (_oiddaManager) _oiddaManager.GetDecisionHistory(result);
        else result?.Clear();
    }

    /// <summary>
    /// Gets the number of verdicts on DDA decisions in the log. 0 without a manager or with adaptive learning off.
    /// </summary>
    public override int EvaluationCount => (_oiddaManager) ? _oiddaManager.EvaluationCount : 0;

    /// <summary>
    /// Replaces the content of <paramref name="result"/> with the verdicts on the DDA decisions, oldest first: each tells if the decision
    /// was effective, neutral, ineffective or counterproductive. Empty without a manager or with adaptive learning off.
    /// </summary>
    public override void GetEvaluationHistory(List<DecisionEvaluation> result)
    {
        if (_oiddaManager) _oiddaManager.GetEvaluationHistory(result);
        else result?.Clear();
    }

    /// <summary>
    /// Replaces the content of <paramref name="result"/> with what the learning knows about each situation of each rule that has verdicts:
    /// how strongly the rule acts now, how long its cooldown is and how much it is trusted. Empty without a manager or unless
    /// <c>ApplyLearning</c> is on. Read only: the learning is not changed from here.
    /// </summary>
    public override void GetRuleTrust(List<RuleTrust> result)
    {
        if (_oiddaManager) _oiddaManager.GetRuleTrust(result);
        else result?.Clear();
    }

    private static bool _warnedEvaluationEvent;

    /// <summary>
    /// Raised when a DDA decision has been judged (after its observation window, or sooner when a newer decision cuts it short).
    /// </summary>
    /// <remarks>It is the manager's event: subscribe once the scene with the OIDDAManager is loaded, and again after a scene change that replaces the manager.</remarks>
    public override event Action<DecisionEvaluation> OnDecisionEvaluated
    {
        add
        {
            if (_oiddaManager) { _oiddaManager.OnDecisionEvaluated += value; return; }

            if (_warnedEvaluationEvent) return;
            _warnedEvaluationEvent = true;
            Debug.LogWarning("[OIDDA] ORS.OnDecisionEvaluated: there is no OIDDAManager in the scene yet, so the subscription was ignored. Subscribe after the scene has loaded.");
        }
        remove
        {
            if (_oiddaManager) _oiddaManager.OnDecisionEvaluated -= value;
        }
    }

    #endregion

    #region Player Experience Model API methods

    /// <summary>
    /// Gets the latest snapshot of the Player Experience Model: Difficulty, Performance, Stress, Engagement, Fatigue and Frustration (0-100),
    /// the challenge gap and the confidence (0-1) of each dimension. Default (every field 0, IsActive false) without a manager or with the model off.
    /// </summary>
    public override PlayerExperience Experience => (_oiddaManager) ? _oiddaManager.Experience : default;

    /// <summary>
    /// Gets the value (0-100) of a dimension of the Player Experience Model. 0 without a manager, with the model off and for Overall.
    /// </summary>
    public override float GetExperience(ExperienceDimension dimension) => (_oiddaManager) ? _oiddaManager.GetExperience(dimension) : 0f;

    /// <summary>
    /// Gets how much a dimension of the Player Experience Model can be trusted (0-1). 0 without a manager, with the model off and for Overall.
    /// </summary>
    public override float GetExperienceConfidence(ExperienceDimension dimension) => (_oiddaManager) ? _oiddaManager.GetExperienceConfidence(dimension) : 0f;

    /// <summary>
    /// Reports that the player failed (died, lost a fight, retried): the frustration rises at the next update of the model.
    /// Every call counts, also several in one frame. Does nothing without a manager or with the model off.
    /// </summary>
    public override void ReportFailure(string reason = "")
    {
        if (!_oiddaManager) return;
        _oiddaManager.ReportFailure(reason);
    }

    /// <summary>
    /// Reports that the player succeeded (checkpoint, fight won): the frustration falls at the next update of the model.
    /// Every call counts, also several in one frame. Does nothing without a manager or with the model off.
    /// </summary>
    public override void ReportSuccess(string reason = "")
    {
        if (!_oiddaManager) return;
        _oiddaManager.ReportSuccess(reason);
    }

    #endregion

    #region Holdout API methods

    /// <summary>
    /// Replaces the content of <paramref name="result"/> with what each rule really does in each situation (rule, direction, Director state): how much better the score
    /// did when the rule was applied than when it was skipped at random, with its standard error. Check <c>IsSufficient</c> first: <c>Effect</c> is NaN without enough cases.
    /// Empty without a manager or with <c>UseHoldouts</c> off. Read only.
    /// </summary>
    public override void GetHoldoutEffects(List<HoldoutEffect> result)
    {
        if (_oiddaManager) _oiddaManager.GetHoldoutEffects(result);
        else result?.Clear();
    }

    /// <summary>
    /// Replaces the content of <paramref name="result"/> with the latest cases (a rule about to fire, applied or held out by chance), oldest first.
    /// Empty without a manager or with <c>UseHoldouts</c> off.
    /// </summary>
    public override void GetHoldoutCases(List<HoldoutCase> result)
    {
        if (_oiddaManager) _oiddaManager.GetHoldoutCases(result);
        else result?.Clear();
    }

    #endregion

    #region Saved learning API methods

    /// <summary>
    /// What OIDDA has learned about this player, as a text the game can save where and when it wants: the estimated skill and, for the holdouts, a summary of each session.
    /// It has no single event and nothing that says who the player is. Keep one for each player. The plugin writes no file.
    /// </summary>
    /// <returns>The state, or null when there is nothing to export from (no manager, or the level is already unloaded): then keep the save as it is.
    /// Call it before unloading the level.</returns>
    public override string ExportLearningState() => (_oiddaManager) ? _oiddaManager.ExportLearningState() : LearningSession.Pending;

    /// <summary>
    /// Goes on from a state made by <see cref="ExportLearningState"/>. Call it at the start of every level (what OIDDA knows is lost when a level is unloaded), or before the first one:
    /// it then waits for the manager. It replaces the skill and the holdouts measured so far.
    /// </summary>
    /// <param name="state">The saved text. Null or empty: a player with no save.</param>
    /// <returns><see langword="true"/> when the state was read. A damaged, incomplete or unknown one never throws: OIDDA starts from zero, with a warning.</returns>
    public override bool ImportLearningState(string state)
    {
        if (_oiddaManager) return _oiddaManager.ImportLearningState(state);
        var valid = OIDDAManager.ReadLearningState(state) != null;
        LearningSession.Pending = valid ? state : null;
        return valid;
    }

    /// <summary>
    /// <see cref="ExportLearningState()"/>, encrypted: it cannot be read, nor changed without being refused, by who does not have the secret.
    /// </summary>
    /// <param name="secret">At least 16 characters, long and random, always the same. It is inside your game, so who takes the game apart can find it.
    /// Add the id of the player profile to it, and the save of a profile does not work in another.</param>
    /// <returns>The encrypted state. Null when there is nothing to export or the secret is too short: then keep the save as it is.</returns>
    public override string ExportLearningState(string secret)
    {
        if (!CheckSecret(secret)) return null;
        var state = ExportLearningState();
        return state == null ? null : LearningCipher.Encrypt(state, secret);
    }

    /// <summary>
    /// <see cref="ImportLearningState(string)"/> of a state encrypted by <see cref="ExportLearningState(string)"/>. One that is not encrypted, was changed, or has another secret
    /// is refused: OIDDA starts from zero, with a warning.
    /// </summary>
    public override bool ImportLearningState(string state, string secret)
    {
        if (string.IsNullOrEmpty(state)) return ImportLearningState(null);

        string plain = null;
        if (CheckSecret(secret))
        {
            plain = LearningCipher.Decrypt(state, secret);
            if (plain == null) Debug.LogWarning("[OIDDA] Saved learning: the state was not used, because it is not encrypted, was changed, or has another secret. OIDDA starts from zero.");
        }
        return ImportLearningState(plain);
    }

    static bool CheckSecret(string secret)
    {
        if (LearningCipher.IsValidSecret(secret)) return true;
        Debug.LogError($"[OIDDA] Saved learning: the secret must have at least {LearningCipher.MinSecretLength} characters. Nothing was exported or imported.");
        return false;
    }

    /// <summary>
    /// Forgets everything learned about the player, for a new game or another player. The save belongs to the game: overwrite it or delete it.
    /// </summary>
    public override void ClearLearningState()
    {
        if (_oiddaManager) _oiddaManager.ClearLearningState();
        else LearningSession.Renew();
    }

    #endregion

    #region Skill estimate API methods

    /// <summary>
    /// Reports that the player has just won or lost a challenge (a fight, a boss, the section between two checkpoints), so the skill estimate learns from it.
    /// Report both the won and the lost ones: only one kind makes the estimate wrong. It does not touch the frustration: that is <see cref="ReportFailure"/> and <see cref="ReportSuccess"/>.
    /// Does nothing without a manager or unless <c>UseExperienceModel</c> and <c>UseSkillEstimate</c> are on.
    /// </summary>
    /// <param name="difficulty">Difficulty of the challenge, 0-100, on the same scale as the Difficulty of the model. Without it the measured Difficulty of now is used; when there is none either, nothing is learned.</param>
    public override void ReportAttempt(bool success, float? difficulty = null)
    {
        if (_oiddaManager) _oiddaManager.ReportAttempt(success, difficulty);
    }

    /// <summary>
    /// Starts a challenge and remembers the measured Difficulty of now. End it with <see cref="EndAttempt"/>, or give it up with <see cref="CancelAttempt"/>.
    /// Several can be open at once, each with its own id. With <c>UseSegmentHistory</c> the forecasts also start from what was lost in the past attempts.
    /// </summary>
    public override void BeginAttempt(string challengeId)
    {
        if (_oiddaManager) _oiddaManager.BeginAttempt(challengeId);
    }

    /// <summary>
    /// Ends a challenge started with <see cref="BeginAttempt"/>: the skill estimate learns from it once, with the difficulty it started with.
    /// Ignored when it is not open (a warning says so with DebugMode on).
    /// </summary>
    public override void EndAttempt(string challengeId, bool success)
    {
        if (_oiddaManager) _oiddaManager.EndAttempt(challengeId, success);
    }

    /// <summary> Gives up a challenge started with <see cref="BeginAttempt"/>: it counts neither as a success nor as a failure. </summary>
    public override void CancelAttempt(string challengeId)
    {
        if (_oiddaManager) _oiddaManager.CancelAttempt(challengeId);
    }

    #endregion
}