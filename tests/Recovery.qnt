module Recovery {
  // A row stands for one immutable mapping or news record. The original
  // backup predates them all and contains a different player's session.
  type State = {
    primary: Set[str], journal: Set[str], observed: Set[str],
    phase: str, epoch: int, reserved: int, fences: int, oldSession: bool
  }
  var s: State

  action init = s' = {
    primary: Set(), journal: Set(), observed: Set(), phase: "open",
    epoch: 1, reserved: 1, fences: 0, oldSession: true
  }

  action commit = {
    nondet row = Set("login", "east", "west", "notice").oneOf()
    all {
      s.phase == "open", not(s.primary.contains(row)),
      row == "login" or s.primary.contains("login"),
      s' = { ...s, primary: s.primary.union(Set(row)), phase: "pending" }
    }
  }
  // After a process crash the next writer can confirm the same outbox.
  action confirm = all {
    s.phase == "pending",
    s' = { ...s, journal: s.primary, phase: "open" }
  }
  action publish = all {
    s.phase == "open", s.observed != s.primary,
    s' = { ...s, observed: s.primary }
  }
  // Starting over is allowed even between the durable fence and replay.
  action load = all {
    s.fences < 3,
    s' = { ...s, primary: Set(), epoch: 1, oldSession: true, phase: "copy" }
  }
  action reserve = all {
    s.phase == "copy",
    s' = { ...s, reserved: s.reserved + 1, fences: s.fences + 1, phase: "fenced" }
  }
  action replay = all {
    s.phase == "fenced",
    s' = { ...s, primary: s.journal, epoch: s.reserved, oldSession: false, phase: "open" }
  }
  action step = any { commit, confirm, publish, load, reserve, replay }

  val safe = and {
    s.observed.subseteq(s.journal),
    s.reserved == s.fences + 1,
    s.phase != "open" or and {
      s.primary == s.journal, s.epoch == s.reserved,
      not(s.oldSession) or s.epoch == 1
    }
  }
}
