# Architecture Decisions

Use this folder for durable architecture notes that would otherwise get lost in chat or scattered release plans.

Preferred contents:

- turn and EOS behavior decisions
- protocol parity notes
- state-machine boundaries
- storage and trust boundary decisions
- any other long-lived implementation contract that should be easy to rediscover later

Current turn-boundary work lives in `turn-boundary-eos-parity.md` and captures the rule that decisive hints or early buffered OGG ASR probes can close a command turn, while OGG EOS and the hard timeout remain safety nets.

Current circadian work lives in `../system-diagram-alignment.md` and captures the robot-side `ALERT` / `RELAXED` / `NAP` / `FALLING_ASLEEP` / `ASLEEP` / `WAKING_UP` / `TURN_AWAY` flow plus the cloud-side sleep-state mirror.

Other notes here: `listen-groups.md` (several robots sharing one transcription), `telemetry-production-safety.md` (capture failure policy), `runtime-operational-metrics.md` (the `OpenJibo.Transport` meter and the Azure-era capacity report) and `runtime-load-test.md` (the Azure-era fake-robot load runs).

When a decision starts as exploration, record the mapping here first, then link the active release plan to it.
