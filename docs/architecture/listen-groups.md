# Listen groups: several robots, one "Hey Jibo"

When at least three robots behind one IP hear the same "Hey Jibo", BEefy transcribes the clearest recording once and gives all of them that text and that end-of-speech moment. Each robot still runs its own turn: household, speaker, skill, reply.

## Flow

1. `ListenGroups.Join` notes the start of every hotphrase listen (`LISTEN` with `hotphrase: true` and a launch rule) with its IP and robot (the MAC that ends the transId). Menu, typed and skill follow-up listens never join.
2. When the first robot's speech ends, starts on that IP are sorted and split into groups. A robot joins when it started within 240 ms of the 1st robot, or 120 ms of the 2nd, 60 ms of the 3rd, 30 ms of the 4th, or 15 ms of the 5th. Under three robots nothing else runs, so one- and two-robot homes have no added delay.
3. `ListenGroupAudio` picks the clearest recording (speech above the room's noise) that at least two others match. The other robots of the group then end their turn on the next 50 ms tick with the shared text.
4. Anything else (different speech, too few matches, a disconnect, an empty result, more than 4 s) falls back to the robot's own transcription.

## Privacy

The same IP does not prove the same room (mobile networks and apartment blocks share IPs). Text only goes to a robot whose own audio matches the recording the text came from: the rise and fall of ten speech bands must correlate, and the waveforms must line up at that same offset. Audio is combined in memory only; the log gets counts, never IPs, names or text.

Two homes playing the same broadcast at the same moment can match, because it is the same sound.

## Measurements (December 2026)

Simulated rooms: 3 to 6 robots, synthetic voices, echo, noise or a TV, different gains, clock drift, 64 kbps Opus. These are not real Jibo microphones.

| Word error rate, 120 rooms, 545 recordings | Nemotron (as BEefyER) | Zipformer (local backup) |
|---|---:|---:|
| Each robot on its own (before) | 34.9% | 79.3% |
| Clearest recording (shipped) | 25.1% | 61.9% |
| Aligned, weighted sum of all | 23.9% | 58.8% |
| Transcribe all and vote | 27.3% | 63.4% |

The sum's lead over the clearest recording is inside the noise (95% interval -5.1 to +2.9 points), and it needs a second recognition pass, so it is not used.

Same-speech check on 100 rooms not used for tuning: 1 of 10,843 unrelated pairs matched; 10% of same-room pairs were rejected, and 96% of rooms still shared.

## Settings (`OpenJibo:Listen:Grouping`)

- `Enabled` (default `true`): `false` turns the feature off.
- `MinimumRobots` (default 3).
- `WindowsMs` (default `[240, 120, 60, 30, 15]`): start windows measured from the group's 1st, 2nd, ... robot.
