using System.Collections.Generic;

namespace WSJTX_Controller
{
    // "This happened" -- the semantic fact a functional module publishes. Never a preformatted
    // sentence; NotificationCenter/NotificationTemplateEngine decide the wording, separately,
    // from ToTokens()'s structured data. Any singular/plural or phrase-building a payload needs
    // (e.g. AwardsNeededEvent.AwardSummary) is done by the event's OWN constructor/formatter
    // code, not inside a template string -- see NotificationTemplateEngine.cs.
    public interface INotificationEvent
    {
        NotificationEventType EventType { get; }

        // Identity to dedup on within NotificationPolicy.RepeatSeconds -- deliberately narrow
        // (e.g. callsign only, never band/frequency) so a value that legitimately drifts
        // between two otherwise-identical occurrences of the same real-world event doesn't
        // defeat dedup. null means "only one instance of this event type is ever meaningfully
        // pending at a time" (e.g. connection state).
        string DedupKey { get; }

        IReadOnlyDictionary<string, string> ToTokens();
    }

    // Notification-joining support (2026-09-11 speech-batching fix). Which of two INDEPENDENT
    // correlation groups a Smart Start lifecycle event belongs to, for SpeechCoordinator's
    // supersession within one (Target, ArmGeneration): Posture is Jimmy's OWN current
    // relationship to the target (armed/waiting/calling/yielded/engaged); Observation is what was
    // most recently decoded the TARGET doing (busy with someone else / appears available). The two
    // never compete -- a surviving Posture fact and a surviving Observation fact for the same
    // target both join into one utterance (e.g. "Waiting to work EA6Y. EA6Y working KX4I, R minus 14.")
    // -- only members of the SAME group ever supersede each other, decided by StateSeq, not by
    // NotificationEventType identity or arrival order (TargetMonitor.ReturnToWaiting() proves the
    // state machine can cycle Yielded -> Waiting within one ArmGeneration, so a fixed "tier" is
    // wrong; only a monotonic sequence captured at the moment each event is raised is correct).
    public enum SmartStartGroup
    {
        Posture,
        Observation,
    }

    // Implemented by all seven SmartStart*Event classes. Target/ArmGeneration/StateSeq/Group are
    // read only by SpeechCoordinator's Now-batch resolution -- they are never formatted into
    // spoken text themselves (Target already appears via each event's own {Target}/{Phrase}
    // token). ArmGeneration/StateSeq come from the SAME TargetMonitor instance
    // (WsjtxClient.StationWatch.cs's _smartStart) that raised the underlying observation.
    public interface ISmartStartCorrelatedEvent : INotificationEvent
    {
        string Target { get; }
        int ArmGeneration { get; }
        int StateSeq { get; }
        SmartStartGroup Group { get; }
    }

    // Routine-status wording rows (2026-09-04). These four types are NOT published through
    // NotificationCenter -- NotificationParkedEventTypesGuardTests enforces that no production
    // file constructs them. Instead WsjtxClient.ShowStatus reads each type's policy Template
    // (and Enabled flag) via NotificationSettings and formats a CLAUSE of the one routine
    // RX/TX/QSO status line from it. The token set here is exactly what ShowStatus can supply
    // at that clause's composition point -- Callsign / Band / Mode -- NOT the fuller
    // publish-point data model (no Grid/Country/Distance -- those need a network lookup that
    // may not have completed at status-render time). The classes still exist as the honest,
    // test-checked contract for what tokens the template validator will accept.
    public sealed class QsoStartedEvent : INotificationEvent
    {
        public string Callsign { get; }
        public string Band { get; }
        public string Mode { get; }

        public QsoStartedEvent(string callsign, string band, string mode)
        {
            Callsign = callsign ?? "";
            Band = band ?? "";
            Mode = mode ?? "";
        }

        public NotificationEventType EventType => NotificationEventType.QsoStarted;
        public string DedupKey => Callsign;

        // Station facts (2026-10-02) -- WsjtxClient.QsoStartedFacts fills them on the status line;
        // here they are the same keys, for the Options field list and preview.
        public string Country { get; set; } = "";
        public string Grid { get; set; } = "";
        public string NewDxcc { get; set; } = "";
        public string NewGrid { get; set; } = "";
        public string Pota { get; set; } = "";
        public string Sota { get; set; } = "";
        public string AlwaysWanted { get; set; } = "";
        public string Awards { get; set; } = "";

        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Callsign"] = Callsign,
            ["Band"] = Band,
            ["Mode"] = Mode,
            ["Country"] = Country,
            ["Grid"] = Grid,
            ["NewDxcc"] = NewDxcc,
            ["NewGrid"] = NewGrid,
            ["Pota"] = Pota,
            ["Sota"] = Sota,
            ["AlwaysWanted"] = AlwaysWanted,
            ["Awards"] = Awards,
        };
    }

    public sealed class QsoCompletedEvent : INotificationEvent
    {
        public string Callsign { get; }
        public string Band { get; }
        public string Mode { get; }
        // Bare values only ("-10", "-14"), never fixed wording -- a template supplies its own
        // labels, e.g. "S {SentReport}, R {ReceivedReport}". "" (never invented) when the
        // completed QSO carried no such report. Optional so every existing 3-arg call site
        // (tests included) keeps compiling unchanged.
        public string SentReport { get; }
        public string ReceivedReport { get; }

        public QsoCompletedEvent(string callsign, string band, string mode,
            string sentReport = "", string receivedReport = "")
        {
            Callsign = callsign ?? "";
            Band = band ?? "";
            Mode = mode ?? "";
            SentReport = sentReport ?? "";
            ReceivedReport = receivedReport ?? "";
        }

        public NotificationEventType EventType => NotificationEventType.QsoCompleted;
        public string DedupKey => Callsign;

        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Callsign"] = Callsign,
            ["Band"] = Band,
            ["Mode"] = Mode,
            ["SentReport"] = SentReport,
            ["ReceivedReport"] = ReceivedReport,
        };
    }

    public sealed class TxMessageChangedEvent : INotificationEvent
    {
        public string Callsign { get; }   // ToCall of the Tx message; may be "CQ"
        public string Message { get; }
        public string Band { get; }
        public string Mode { get; }

        public TxMessageChangedEvent(string callsign, string message, string band = null, string mode = null)
        {
            Callsign = callsign ?? "";
            Message = message ?? "";
            Band = band ?? "";
            Mode = mode ?? "";
        }

        public NotificationEventType EventType => NotificationEventType.TxMessageChanged;
        public string DedupKey => Message;

        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Callsign"] = Callsign,
            ["Message"] = Message,
            ["Band"] = Band,
            ["Mode"] = Mode,
        };
    }

    // The receive-cycle summary clause of the routine status line (2026-09-04). Like the three
    // above, NOT published -- ShowStatus formats it from this type's policy Template. Tokens are
    // the counts/classification Jimmy already computes for the "N available stations" summary,
    // offered both as self-contained phrases (empty when N/A -- what the default template uses,
    // so the shipped wording is unchanged) and as bare counts for operators who want to write
    // their own phrasing. Award-needed info folds in here ({Awards} / {AwardCount}) -- there is
    // no separate award announcement.
    public sealed class ReceiveCycleSummaryEvent : INotificationEvent
    {
        public NotificationEventType EventType => NotificationEventType.ReceiveCycleSummary;
        public string DedupKey => null;
        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["AvailableCount"] = "", ["Stations"] = "", ["ToYou"] = "",
            ["NewDxcc"] = "", ["Wanted"] = "", ["Awards"] = "",
            ["NewDxccCount"] = "", ["WantedCount"] = "", ["AwardCount"] = "", ["Band"] = "",
            ["NewGrid"] = "", ["AlwaysWanted"] = "", ["Pota"] = "", ["Sota"] = "",
        };
    }

    // The state verb of the routine idle receive line (2026-09-05). NOT published --
    // ShowStatus formats it from this type's policy Template ("{State}" by default).
    public sealed class ReceiveStateSummaryEvent : INotificationEvent
    {
        public NotificationEventType EventType => NotificationEventType.ReceiveStateSummary;
        public string DedupKey => null;
        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["State"] = "",
        };
    }

    // The advanced-call-layout side name ("RX1" / "TX2") of the routine idle receive line
    // (2026-09-05). NOT published -- ShowStatus formats it from this type's "{Side}" Template.
    public sealed class ReceiveSideIdEvent : INotificationEvent
    {
        public NotificationEventType EventType => NotificationEventType.ReceiveSideId;
        public string DedupKey => null;
        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Side"] = "",
        };
    }

    // The operating-mode descriptor of the routine idle receive line (2026-09-05). NOT
    // published -- ShowStatus formats it from this type's policy Template.
    public sealed class OperatingModeSummaryEvent : INotificationEvent
    {
        public NotificationEventType EventType => NotificationEventType.OperatingModeSummary;
        public string DedupKey => null;
        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Mode"] = "", ["SubMode"] = "",
        };
    }

    public sealed class ReceivedReplyEvent : INotificationEvent
    {
        public NotificationEventType EventType => NotificationEventType.ReceivedReply;
        public string DedupKey => null;
        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Received"] = "", ["Previous"] = "", ["Callsign"] = "",
        };
    }

    public sealed class NoDecodeWarningEvent : INotificationEvent
    {
        public NotificationEventType EventType => NotificationEventType.NoDecodeWarning;
        public string DedupKey => null;
        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Mode"] = "",
        };
    }

    public sealed class AwardsNeededEvent : INotificationEvent
    {
        public string Callsign { get; }
        public int AwardCount { get; }
        public IReadOnlyList<string> Awards { get; }
        public string AwardSummary { get; }   // pre-pluralized, e.g. "1 award needed"
        public string Country { get; }

        public AwardsNeededEvent(string callsign, int awardCount, IReadOnlyList<string> awards,
            string awardSummary, string country = null)
        {
            Callsign = callsign ?? "";
            AwardCount = awardCount;
            Awards = awards ?? System.Array.Empty<string>();
            AwardSummary = awardSummary ?? "";
            Country = country ?? "";
        }

        public NotificationEventType EventType => NotificationEventType.AwardsNeeded;
        public string DedupKey => Callsign;

        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Callsign"] = Callsign,
            ["AwardSummary"] = AwardSummary,
            ["AwardList"] = string.Join(", ", Awards),
            ["Country"] = Country,
        };
    }

    // Jimmy's transmit was resumed automatically for a stalled QSO (the native engine's own
    // wait-and-reply cooperation, seen via StatusMessage.TxEnableClk). Published from
    // WsjtxClient.HandleUnsolicitedTxResume. Callsign is the station Jimmy is now back to
    // working. DedupKey = Callsign so two different stalled QSOs resuming don't dedup each
    // other, but a rapid double-fire for the same one does.
    public sealed class AutoTxResumeEvent : INotificationEvent
    {
        public string Callsign { get; }

        public AutoTxResumeEvent(string callsign)
        {
            Callsign = callsign ?? "";
        }

        public NotificationEventType EventType => NotificationEventType.AutoTxResume;
        public string DedupKey => Callsign;

        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Callsign"] = Callsign,
        };
    }

    // Station Watch WatchStarted/WatchStopped (2.0.63) -- shares one class since both are just
    // "the watched callsign", published from TargetMonitor.Observed via StationWatch/
    // TargetMonitorGlue.cs. DedupKey = Target so starting/stopping the SAME call twice in a row
    // (shouldn't normally happen -- Start()/Stop() are themselves idempotent no-ops when already
    // in that state) doesn't double-announce.
    public sealed class StationWatchLifecycleEvent : INotificationEvent
    {
        private readonly NotificationEventType _type;
        public string Target { get; }

        public StationWatchLifecycleEvent(NotificationEventType type, string target)
        {
            _type = type;
            Target = target ?? "";
        }

        public NotificationEventType EventType => _type;
        public string DedupKey => Target;

        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Target"] = Target,
        };
    }

    // The CQ/addressing/report/RRR/RR73/73/peer-observed family -- one generic type (see
    // NotificationEventType.StationWatchActivity's own comment). `Phrase` is TargetMonitor
    // glue's own pre-worded natural-language phrase (built once, not by the template engine) so
    // the DEFAULT wording never depends on template-token composition; Target/Peer/Value/Kind
    // are also exposed for an operator who wants their own template. DedupKey folds in the raw
    // message so two genuinely different observations for the same target never dedup each other,
    // while an identical repeat (SuppressUnchanged, if the operator turns it on) still can.
    public sealed class StationWatchActivityEvent : INotificationEvent
    {
        public string Phrase { get; }
        public string Target { get; }
        public string Peer { get; }
        public string Value { get; }
        public string Kind { get; }

        public StationWatchActivityEvent(string phrase, string target, string peer, string value, string kind)
        {
            Phrase = phrase ?? "";
            Target = target ?? "";
            Peer = peer ?? "";
            Value = value ?? "";
            Kind = kind ?? "";
        }

        public NotificationEventType EventType => NotificationEventType.StationWatchActivity;
        public string DedupKey => $"{Target}|{Kind}|{Peer}|{Value}";

        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Phrase"] = Phrase,
            ["Target"] = Target,
            ["Peer"] = Peer,
            ["Value"] = Value,
            ["Kind"] = Kind,
        };
    }

    public sealed class StationWatchAmbiguousEvent : INotificationEvent
    {
        public string Target { get; }

        public StationWatchAmbiguousEvent(string target) { Target = target ?? ""; }

        public NotificationEventType EventType => NotificationEventType.StationWatchAmbiguous;
        public string DedupKey => Target;

        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Target"] = Target,
        };
    }

    // The repetitive "still waiting" progress nudge -- at most one per completed appropriate
    // receive opportunity (TargetMonitor.OnReceivePeriodComplete), never per poll tick. Also
    // used for the "waiting for a current decode / no recent decode" auto-start declines, which
    // are the same "Jimmy still hasn't got what it needs" idea. Speech OFF by default.
    // `Phrase` is a fully-worded sentence built at the call site (the default template is just
    // "{Phrase}") so the wording never depends on token composition; `{Target}` and the
    // "{Progress}" fragment stay available for a custom template. Progress is "1 of 2" for a
    // true silence-progress observation; for the non-progress paths (a revalidation-decline, a
    // "waiting for another decode" nudge) there is no count.
    //
    // KR4NO live-radio audit, 2026-09-08: a custom template that wrote "waiting {Progress}."
    // rendered "KR4NO not heard, waiting ." on a non-progress event. The exact PRE-2.0.67
    // default is migrated to "{Phrase}" in NotificationSettings.LoadFromIni; as a belt-and-
    // suspenders for any other hand-crafted "{Progress}" template, ToTokens() never emits an
    // empty {Progress} -- it falls back to the fully-worded Phrase so the sentence is always
    // complete and truthful, never a dangling "waiting .".
    public sealed class SmartStartWaitingEvent : ISmartStartCorrelatedEvent
    {
        public string Target { get; }
        public string Phrase { get; }
        public string Progress { get; }
        public int ArmGeneration { get; }
        public int StateSeq { get; }
        public SmartStartGroup Group => SmartStartGroup.Posture;

        public SmartStartWaitingEvent(string target, string phrase, string progress = "",
            int armGeneration = 0, int stateSeq = 0)
        {
            Target = target ?? "";
            Phrase = phrase ?? "";
            Progress = progress ?? "";
            ArmGeneration = armGeneration;
            StateSeq = stateSeq;
        }

        public NotificationEventType EventType => NotificationEventType.SmartStartWaiting;
        public string DedupKey => Target;

        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Target"] = Target,
            ["Phrase"] = Phrase,
            // Never a blank {Progress}: a custom "... waiting {Progress}." template must not be
            // able to render "waiting ." on a non-progress event. Fall back to the worded Phrase.
            ["Progress"] = string.IsNullOrWhiteSpace(Progress) ? Phrase : Progress,
        };
    }

    // Smart Start narration pass (2026-09-07). All four share the "just the target callsign"
    // shape; each is its own type only so the operator can turn them on/off and re-word them
    // independently in Options > Notifications (they carry genuinely distinct operational
    // meaning -- request taken / target busy elsewhere / Jimmy standing by / target engaged us).
    public sealed class SmartStartArmedEvent : ISmartStartCorrelatedEvent
    {
        public string Target { get; }
        public int ArmGeneration { get; }
        public int StateSeq { get; }
        public SmartStartGroup Group => SmartStartGroup.Posture;
        public SmartStartArmedEvent(string target, int armGeneration = 0, int stateSeq = 0)
        {
            Target = target ?? "";
            ArmGeneration = armGeneration;
            StateSeq = stateSeq;
        }
        public NotificationEventType EventType => NotificationEventType.SmartStartArmed;
        public string DedupKey => Target;
        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Target"] = Target,
        };
    }

    // The target is mid-exchange with (or being called by) someone else. `Phrase` is a fully
    // worded sentence built at the call site (the default template is just "{Phrase}") that
    // degrades cleanly: "X working Y, minus 8." with a known peer + report, "X working Y." with
    // just a peer, "X working another station." when the peer couldn't be parsed. Operator
    // feedback, 2026-09-23: the earlier "X to Y" wording for the middle two cases read as
    // ambiguous/confusable with FT8's own directional "to" (who a decode is addressed to,
    // unrelated) -- "working" now matches the peerless fallback's own verb, so all three cases
    // read as one consistent family. The `{Target}` / `{Peer}` / `{Report}` fragments stay
    // available for an operator's own template.
    // DedupKey folds in the peer so the line re-announces each time the target turns to a NEW
    // station (naturally the right cadence in FT8 and FT4 alike), while several decodes for the
    // SAME peer in one exchange still collapse via RepeatSeconds.
    // Marks a station fact as a repeat: "K1ABC working K2XYZ." -> "K1ABC still working K2XYZ."
    // Only when the phrase opens with the station's call -- anything else is left as it is.
    public static class RepeatPhrase
    {
        public static string Mark(string phrase, string target, string stillWord)
        {
            if (string.IsNullOrEmpty(phrase) || string.IsNullOrEmpty(target) || string.IsNullOrEmpty(stillWord)) return phrase;
            if (!phrase.StartsWith(target + " ", System.StringComparison.Ordinal)) return phrase;
            return target + " " + stillWord + " " + phrase.Substring(target.Length + 1);
        }
    }

    public sealed class SmartStartTargetBusyEvent : ISmartStartCorrelatedEvent
    {
        public string Target { get; }
        public string Peer { get; }
        public string Report { get; }
        public string Phrase { get; private set; }

        // A repeated, unchanged fact (operator, 2026-10-02): "K1ABC still working K2XYZ".
        public SmartStartTargetBusyEvent AsRepeat(string stillWord)
        {
            Phrase = RepeatPhrase.Mark(Phrase, Target, stillWord);
            return this;
        }
        public int ArmGeneration { get; private set; }
        public int StateSeq { get; private set; }
        public SmartStartGroup Group => SmartStartGroup.Observation;

        // `report` is the SPOKEN form ("minus 8", "R minus 5"), "" when the decode carried none.
        public SmartStartTargetBusyEvent(string target, string peer = "", string report = "",
            int armGeneration = 0, int stateSeq = 0)
        {
            Target = target ?? "";
            Peer = peer ?? "";
            Report = report ?? "";
            Phrase = BuildPhrase(Target, Peer, Report);
            ArmGeneration = armGeneration;
            StateSeq = stateSeq;
        }

        private SmartStartTargetBusyEvent(string target, string phrase, bool _)
        {
            Target = target ?? "";
            Peer = "";
            Report = "";
            Phrase = phrase ?? "";
        }

        // Operator policy (2026-09-08): the target is calling CQ -- a positive opening, not a
        // "busy" fact, but it rides this same event's config row / per-target dedup + 30 s
        // RepeatSeconds fold so a target that keeps CQing without hearing us is narrated once,
        // not every period. "{Phrase}" (the default template) renders "X calling CQ."
        public static SmartStartTargetBusyEvent Cq(string target, int armGeneration = 0, int stateSeq = 0) =>
            new SmartStartTargetBusyEvent(target ?? "", $"{target} calling CQ.", false)
                { ArmGeneration = armGeneration, StateSeq = stateSeq };

        // N4BP live-radio audit -- fix 3: the decoded FT8 fact, not a translated state. "N4BP
        // working KZ4MW, minus 15." / "N4BP working KZ4MW, RR73." / "N4BP working KZ4MW." /
        // "N4BP working another station." (`report` is already the spoken form -- "minus 15" /
        // "R minus 15" / "RR73"). Wording fix, 2026-09-23: was "N4BP to KZ4MW" -- "to" read as
        // ambiguous against FT8's own directional "to" (who a decode is addressed to). "working"
        // matches the peerless fallback below, so all three cases share one verb.
        private static string BuildPhrase(string target, string peer, string report)
        {
            if (string.IsNullOrEmpty(peer)) return $"{target} working another station.";
            if (string.IsNullOrEmpty(report)) return $"{target} working {peer}.";
            return $"{target} working {peer}, {report}.";
        }

        public NotificationEventType EventType => NotificationEventType.SmartStartTargetBusy;
        public string DedupKey => $"{Target}|{Peer}";
        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Target"] = Target,
            ["Phrase"] = Phrase,
            ["Peer"] = Peer,
            ["Report"] = Report,
        };
    }

    public sealed class SmartStartYieldedEvent : ISmartStartCorrelatedEvent
    {
        public string Target { get; }
        public int ArmGeneration { get; }
        public int StateSeq { get; }
        public SmartStartGroup Group => SmartStartGroup.Posture;
        public SmartStartYieldedEvent(string target, int armGeneration = 0, int stateSeq = 0)
        {
            Target = target ?? "";
            ArmGeneration = armGeneration;
            StateSeq = stateSeq;
        }
        public NotificationEventType EventType => NotificationEventType.SmartStartYielded;
        public string DedupKey => Target;
        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Target"] = Target,
        };
    }

    public sealed class SmartStartEngagedEvent : ISmartStartCorrelatedEvent
    {
        public string Target { get; }
        public int ArmGeneration { get; }
        public int StateSeq { get; }
        public SmartStartGroup Group => SmartStartGroup.Posture;
        public SmartStartEngagedEvent(string target, int armGeneration = 0, int stateSeq = 0)
        {
            Target = target ?? "";
            ArmGeneration = armGeneration;
            StateSeq = stateSeq;
        }
        public NotificationEventType EventType => NotificationEventType.SmartStartEngaged;
        public string DedupKey => Target;
        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Target"] = Target,
        };
    }

    public sealed class SmartStartTargetAvailableEvent : ISmartStartCorrelatedEvent
    {
        public string Target { get; }
        public int ArmGeneration { get; }
        public int StateSeq { get; }
        public SmartStartGroup Group => SmartStartGroup.Observation;

        public SmartStartTargetAvailableEvent(string target, int armGeneration = 0, int stateSeq = 0)
        {
            Target = target ?? "";
            ArmGeneration = armGeneration;
            StateSeq = stateSeq;
        }

        public NotificationEventType EventType => NotificationEventType.SmartStartTargetAvailable;
        public string DedupKey => Target;

        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Target"] = Target,
        };
    }

    public sealed class SmartStartCallStartingEvent : ISmartStartCorrelatedEvent
    {
        public string Target { get; }
        public int ArmGeneration { get; }
        public int StateSeq { get; }
        public SmartStartGroup Group => SmartStartGroup.Posture;

        public SmartStartCallStartingEvent(string target, int armGeneration = 0, int stateSeq = 0)
        {
            Target = target ?? "";
            ArmGeneration = armGeneration;
            StateSeq = stateSeq;
        }

        public NotificationEventType EventType => NotificationEventType.SmartStartCallStarting;
        public string DedupKey => Target;

        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Target"] = Target,
        };
    }

    // Which call Smart Mode is on for its station (2026-12-10), counted per station across its
    // whole effort, the way the Repeat limit counts. Outside Smart Mode's Posture/Observation
    // groups on purpose: a count is never superseded by another Smart Mode fact.
    public sealed class SmartStartCallAttemptEvent : INotificationEvent
    {
        public string Target { get; }
        public int Attempt { get; }
        public int Limit { get; }

        public SmartStartCallAttemptEvent(string target, int attempt, int limit)
        {
            Target = target ?? "";
            Attempt = attempt;
            Limit = limit;
        }

        public NotificationEventType EventType => NotificationEventType.SmartStartCallAttempt;
        public string DedupKey => Target + "#" + Attempt;

        // 1st, 2nd, 3rd, 4th ... 11th, 12th, 13th ... 21st.
        public static string Ordinal(int n)
        {
            int h = System.Math.Abs(n) % 100, t = System.Math.Abs(n) % 10;
            string suffix = h >= 11 && h <= 13 ? "th" : t == 1 ? "st" : t == 2 ? "nd" : t == 3 ? "rd" : "th";
            return n + suffix;
        }

        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Target"] = Target,
            ["Progress"] = Limit > 0 ? $"{Attempt} of {Limit}" : Attempt.ToString(),
            ["Attempt"] = Attempt.ToString(),
            ["AttemptOrdinal"] = Ordinal(Attempt),
            ["Limit"] = Limit.ToString(),
        };
    }

    // The same count for a station called with Smart Mode off (KF4CCG, 2026-12-15): the count
    // Jimmy uses to give up (calls in a row with no answer), out of the Repeat limit in use.
    public sealed class ManualCallAttemptEvent : INotificationEvent
    {
        public string Target { get; }
        public int Attempt { get; }
        public int Limit { get; }

        public ManualCallAttemptEvent(string target, int attempt, int limit)
        {
            Target = target ?? "";
            Attempt = attempt;
            Limit = limit;
        }

        public NotificationEventType EventType => NotificationEventType.ManualCallAttempt;
        public string DedupKey => Target + "#" + Attempt;

        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Target"] = Target,
            ["Progress"] = Limit > 0 ? $"{Attempt} of {Limit}" : Attempt.ToString(),
            ["Attempt"] = Attempt.ToString(),
            ["AttemptOrdinal"] = SmartStartCallAttemptEvent.Ordinal(Attempt),
            ["Limit"] = Limit.ToString(),
        };
    }

    public sealed class ConnectionLostEvent : INotificationEvent
    {
        public string Detail { get; }

        public ConnectionLostEvent(string detail = "")
        {
            Detail = detail ?? "";
        }

        public NotificationEventType EventType => NotificationEventType.ConnectionLost;
        public string DedupKey => null;

        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Detail"] = Detail,
        };
    }

    public enum ErrorSeverity
    {
        Warning,
        Error,
    }

    public sealed class ErrorWarningEvent : INotificationEvent
    {
        public ErrorSeverity Severity { get; }
        public string Source { get; }   // e.g. "Radio", "Native engine"
        public string Detail { get; }

        public ErrorWarningEvent(ErrorSeverity severity, string source, string detail)
        {
            Severity = severity;
            Source = source ?? "";
            Detail = detail ?? "";
        }

        public NotificationEventType EventType => NotificationEventType.ErrorWarning;
        public string DedupKey => Source + "|" + Detail;

        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Source"] = Source,
            ["Detail"] = Detail,
            ["Severity"] = Severity.ToString(),
        };
    }

    // Clock-sync notification, 2026-08-12: WsjtxClient.BandAudio.cs's CalcAvgTimeOffset is the
    // one and only publisher of either of these -- see its own comment for the transition-gate
    // logic (fires once per bad<->good transition, never every period). DedupKey is null on
    // both: there is only ever ONE meaningfully-pending clock condition at a time (matching
    // ConnectionClosed/ConnectionLost's own null-DedupKey convention), so
    // NotificationDedupThrottle's RepeatSeconds (a real config option, default 60s on both --
    // see NotificationDefaults.cs) is a pure flap-guard backstop against rapid oscillation right
    // at the threshold, not the mechanism that prevents "every period" chatter -- the transition
    // gate in CalcAvgTimeOffset already does that structurally.
    // Space weather (2026-11-09): SpaceWeatherAlerts is the only publisher, once per watch / flare /
    // proton event (and again only when it grows). DedupKey is that event's own key.
    public sealed class SpaceWeatherEvent : INotificationEvent
    {
        private readonly Dictionary<string, string> _tokens;

        public SpaceWeatherEvent(NotificationEventType type, string dedupKey, Dictionary<string, string> tokens)
        {
            EventType = type;
            DedupKey = dedupKey;
            _tokens = tokens ?? new Dictionary<string, string>();
        }

        public NotificationEventType EventType { get; }
        public string DedupKey { get; }
        public IReadOnlyDictionary<string, string> ToTokens() => _tokens;
    }

    // WSPR (2026-12-22): WsjtxClient.Wspr publishes it once per new station per band.
    public sealed class WsprHeardEvent : INotificationEvent
    {
        private readonly Dictionary<string, string> _tokens;

        public WsprHeardEvent(string call, string distance, int snr, string band)
        {
            DedupKey = "wspr:" + call + "|" + band;
            _tokens = new Dictionary<string, string>
            {
                ["Call"] = call ?? "",
                ["Distance"] = distance ?? "",
                ["Snr"] = snr.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Band"] = band ?? "",
            };
        }

        public NotificationEventType EventType => NotificationEventType.WsprHeard;
        public string DedupKey { get; }
        public IReadOnlyDictionary<string, string> ToTokens() => _tokens;
    }

    // The chat window (2026-12-23): text as it is read out. Every piece is new, so each has its own key.
    public sealed class ChatTextEvent : INotificationEvent
    {
        private static long _seq;
        private readonly Dictionary<string, string> _tokens;

        public ChatTextEvent(string text, string mode)
        {
            DedupKey = "chat:" + System.Threading.Interlocked.Increment(ref _seq).ToString(System.Globalization.CultureInfo.InvariantCulture);
            _tokens = new Dictionary<string, string> { ["Text"] = text ?? "", ["Mode"] = mode ?? "" };
        }

        public NotificationEventType EventType => NotificationEventType.ChatText;
        public string DedupKey { get; }
        public IReadOnlyDictionary<string, string> ToTokens() => _tokens;
    }

    public sealed class ClockOutOfSyncEvent : INotificationEvent
    {
        public double OffsetSeconds { get; }
        public string Mode { get; }

        public ClockOutOfSyncEvent(double offsetSeconds, string mode)
        {
            OffsetSeconds = offsetSeconds;
            Mode = mode ?? "";
        }

        public NotificationEventType EventType => NotificationEventType.ClockOutOfSync;
        public string DedupKey => null;

        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["ClockOffset"] = OffsetSeconds.ToString("F1", System.Globalization.CultureInfo.InvariantCulture),
            ["Mode"] = Mode,
        };
    }

    public sealed class ClockSyncedEvent : INotificationEvent
    {
        public string Mode { get; }

        public ClockSyncedEvent(string mode)
        {
            Mode = mode ?? "";
        }

        public NotificationEventType EventType => NotificationEventType.ClockSynced;
        public string DedupKey => null;

        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Mode"] = Mode,
        };
    }

    // Recovery companion to ErrorWarningEvent's "Radio CAT link lost" (WsjtxClient.Direct.cs's
    // DirectApplyStatus -- same transition-gated check, opposite edge: only announces when
    // _lastCatOk transitions false -> true, never on the first-ever reading of a session). Its
    // own dedicated type rather than reusing ErrorWarningEvent -- this isn't
    // an error/warning at all (ErrorSeverity has no "recovered" value, and forcing good news
    // through an error-shaped "{Source}: {Detail}" template would read oddly). DedupKey null:
    // only ever one meaningfully-pending CAT-link condition at a time, matching
    // ConnectionLost/ClockSynced's own null-DedupKey convention.
    public sealed class RadioCatRecoveredEvent : INotificationEvent
    {
        // Nexus 1.24: " Transmit is off. Press ... to transmit again." while transmit stays off
        // after the outage; "" otherwise.
        public string TransmitNote { get; }
        public RadioCatRecoveredEvent(string transmitNote = "") { TransmitNote = transmitNote ?? ""; }
        public NotificationEventType EventType => NotificationEventType.RadioCatRecovered;
        public string DedupKey => null;
        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["TransmitNote"] = TransmitNote,
        };
    }

    // Nexus 1.24 (2026-11-12): Nexus turned transmit off because the radio stopped answering CAT.
    public sealed class TransmitOffCatEvent : INotificationEvent
    {
        public string HowToResume { get; }
        public TransmitOffCatEvent(string howToResume) { HowToResume = howToResume ?? ""; }
        public NotificationEventType EventType => NotificationEventType.TransmitOffCat;
        public string DedupKey => null;
        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["HowToResume"] = HowToResume,
        };
    }

    // Nexus 1.25 (2026-11-20): Nexus stepped the JTDX preset down because a decode ran late.
    // {Change} is a pre-built phrase: " JTDX preset now Keen." or " Already at Easy."
    public sealed class DecoderSteppedDownEvent : INotificationEvent
    {
        public string Change { get; }
        public DecoderSteppedDownEvent(string change) { Change = change ?? ""; }
        public NotificationEventType EventType => NotificationEventType.DecoderSteppedDown;
        public string DedupKey => null;
        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Change"] = Change,
        };
    }

    // 2026-12-09 (KC1QXL / KO3B): the station we were calling signed off (RR73/RRR/73) before
    // any signal report was exchanged; the contact ended and was not logged, as Nexus does.
    public sealed class QsoNotLoggedNoReportEvent : INotificationEvent
    {
        public string Callsign { get; }
        public QsoNotLoggedNoReportEvent(string callsign) { Callsign = callsign ?? ""; }
        public NotificationEventType EventType => NotificationEventType.QsoNotLoggedNoReport;
        public string DedupKey => Callsign;
        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["Callsign"] = Callsign,
        };
    }

    // The rig's CAT link going down. Its own type (not ErrorWarningEvent) so the default
    // announcement is concise, generic operator wording -- Nexus/Hamlib's raw cat_detail
    // ("RPRT -20", escaped newline data, rigctld/backend phrasing) never reaches speech through
    // the generic "{Source}: {Detail}" error template. The full cat_detail is still carried on
    // Detail for diagnostics/logging and is offered as the {Detail} template variable for
    // anyone who deliberately wants it. {Connection} is a pre-built phrase (formatter code, not
    // a template expression -- same rule AwardsNeededEvent.AwardSummary follows) describing the
    // CONFIGURED CAT connection: " on COM4 at 115200 baud", " on COM4", or "" when neither is
    // configured (e.g. an external rigctld). Nothing here is rig-brand-specific.
    public sealed class RadioCatLostEvent : INotificationEvent
    {
        public string RigModel { get; }   // Hamlib rig-model id as configured (may be ""/a number)
        public string ComPort { get; }
        public string BaudRate { get; }
        public string Detail { get; }     // full Nexus/Hamlib cat_detail -- diagnostics / opt-in {Detail}

        public RadioCatLostEvent(string rigModel, string comPort, string baudRate, string detail)
        {
            RigModel = rigModel ?? "";
            ComPort = comPort ?? "";
            BaudRate = baudRate ?? "";
            Detail = detail ?? "";
        }

        public NotificationEventType EventType => NotificationEventType.RadioCatLost;
        // Only ever one meaningfully-pending CAT-link condition at a time, matching
        // RadioCatRecovered/ConnectionLost's own null-DedupKey convention.
        public string DedupKey => null;

        // " on COM4 at 115200 baud" / " on COM4" / "" -- leading space so the template reads
        // naturally when it's empty ("The radio is not responding").
        public string ConnectionPhrase
        {
            get
            {
                bool hasPort = !string.IsNullOrWhiteSpace(ComPort);
                bool hasBaud = !string.IsNullOrWhiteSpace(BaudRate);
                if (hasPort && hasBaud) return $" on {ComPort.Trim()} at {BaudRate.Trim()} baud";
                if (hasPort) return $" on {ComPort.Trim()}";
                return "";
            }
        }

        public IReadOnlyDictionary<string, string> ToTokens() => new Dictionary<string, string>
        {
            ["RigModel"] = RigModel,
            ["ComPort"] = ComPort,
            ["BaudRate"] = BaudRate,
            ["Connection"] = ConnectionPhrase,
            ["Detail"] = Detail,
        };
    }

    // Shared empty-token-dictionary singleton for events with nothing to substitute --
    // avoids allocating a fresh empty Dictionary on every ToTokens() call for these.
    internal static class EmptyTokens
    {
        public static readonly IReadOnlyDictionary<string, string> Instance =
            new Dictionary<string, string>();
    }
}
