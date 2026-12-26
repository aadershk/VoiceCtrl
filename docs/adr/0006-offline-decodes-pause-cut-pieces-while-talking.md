# Offline decodes a Dictation in pause-cut pieces while it is spoken, not as a stream

Until 4.1, Offline heard nothing until the key was released, then decoded the whole recording: a
one-minute Dictation waited about 7 s on a fast PC and 10-13 s on a 4-core laptop before any cleanup,
and its Smart cleanup was usually skipped as too long (research 41-03). Ticket 16 (VED-100) moves
the work into the time the person is talking. How it does that shapes accuracy, the Retry path and
meeting transcription (ticket 27), so it is recorded here.

What was decided (2026-11-14):

- **Pieces cut at pauses, decoded by today's offline model, not a streaming model.** The recorder
  makes a live 16 kHz copy, a cutter puts each cut in the middle of a pause, and one background
  worker decodes each finished piece with the same sherpa-onnx Parakeet or Whisper and the same
  Dictionary hotwords. We rejected Parakeet Unified's buffered streaming (only through transcribe.cpp,
  which drops the hotwords, and about half a laptop's CPU while talking; research 41-33) and Nemotron
  streaming (needs sherpa-onnx 2.0). Handy's chunker is the model for the cutter, with VoiceCtrl's
  own piece lengths.
- **Pieces of 20 to 26 s, chosen for accuracy.** On the 40 dev clips and ten one-minute Dictations
  made from them, 10 s pieces cost 0.3 to 0.6 points of word error against whole clips, while 20 s
  pieces matched whole clips and beat a minute decoded whole (8.7% against 9.3%). The 26 s cap keeps
  the last piece, the one left at the release, under about 4 s on a 4-core laptop. Shorter pieces
  would shorten the wait for Smart cleanup, but the owner's rule is accuracy first (2026-11-14).
- **A piece with no speech is not decoded.** The cut often lands in the pause before the release;
  decoded alone, it came back as "Mm-hmm." in most of the 40 dev clips (insertions rose from 24 to 76).
- **The whole clip is cut the same way.** A Retry, a fallback and the bench cut a finished recording
  where a live one is cut, so the same audio gives the same text. If a piece fails or the live copy
  lost samples, the whole recording is decoded after the release instead.
- **Smart cleanup a part at a time, layout once.** Where Smart cleanup runs, the text so far is split
  at sentence ends of 40 words or more, never inside a spoken list or before a spoken correction, and
  each part is cleaned while the person talks. The paste layout (lists, email parts, chat paragraphs,
  Style) runs once on the whole text. Everything after the release shares one budget: 8 s for a
  long Dictation (owner, after seeing tidied one-minute Dictations wait 11-20 s on the owner's PC under
  4.1 · 17's 20 s rule), 20 s when what is left holds a spoken correction. What can't be cleaned in
  that time, including a part still being cleaned when it runs out, gets the lighter cleanup.
- **Online is unchanged.** It sends the whole recording after the release; decoding it here as well
  would only cost the PC.
