# Worker standards — coordinator-curated human feedback only
<!-- folded verbatim into every rendered worker/verifier spec; keep terse; nothing derivable from code/specs/ADRs belongs here -->
- Comment-verbosity hook: commit with [comment-verbosity-ok] in the message only when the extra comment lines are XML docs on public API (plus spec-required notes). Any other comment overflow: trim, never override. (Human ruling 2026-12-08, dashboard thread th_237d23c452.)
