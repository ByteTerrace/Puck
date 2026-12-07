---
name: media
description: "Maps Puck audio and recording, including synthesis, speakers, cues, music clocks, HUD speech, offline audio export, and windowed capture."
---

# Media

| Task | Start here |
|---|---|
| Produce audible playback | `Puck.Audio`, `WorldAudioDirector` and `WorldVoicePatchFactory`. |
| Change a cue, score or voice | Follow delivered ticks into the listener's `MusicDirector`. Authority owns the deterministic `MusicClock` and `VoiceBabbler`. HUD text speech uses `TextSpeechSource` and the authored voice. |
| Record a clip | `RecordingDocumentValidator`, `RecordingSession`, `FrameSlotQueue` and `MatroskaMuxer` in `Puck.Recording`. |

Feed cues through the delivered view of the authority so a remote listener hears the same events as a local one. If an audio endpoint fails, the pump parks and retries. A full recording slot queue drops and counts the incoming frame. Keep AV1 framing through `Av1Obu.TryRead`.

Use `audio.render` for offline speech and `audio.mix.render` for the world's synthesized mix, `capture.start`, `capture.status` and `capture.stop` for a windowed clip. Use the simulation clock for a deterministic clip without audio. The wall clock is the default. For a still, use `world.screenshot`. [Console commands](../../../docs/reference/commands.md), [audio reference](../../../docs/reference/audio.md) and [recording reference](../../../docs/reference/recording.md).

## Route adjacent work

| Skill | For |
|---|---|
| [platform](../platform/SKILL.md) | Native audio, camera and recording providers. |
| [puck-world](../puck-world/SKILL.md) | Authored cues, tick delivery and World runs. |
| [rendering](../rendering/SKILL.md) | GPU frame capture and visual evidence. |
