"""Lightweight NumPy-based acoustic feature extractor and bounded async processor."""

from __future__ import annotations

import asyncio
import logging
import time
from collections import deque
from collections.abc import Callable
from typing import Any

import numpy as np

from apps.agent.emotion.acoustic_config import AcousticConfig
from apps.agent.emotion.acoustic_models import AcousticObservation

logger = logging.getLogger("mindcare-acoustic")


class BoundedAudioBuffer:
    """Bounded per-turn audio accumulator that never grows past max_buffer_duration_ms."""

    def __init__(self, max_duration_ms: float = 30000.0) -> None:
        self._max_duration_ms = max_duration_ms
        self._chunks: deque[bytes] = deque()
        self._total_samples = 0
        self._sample_rate: int | None = None
        self._num_channels: int = 1

    @property
    def sample_rate(self) -> int | None:
        return self._sample_rate

    @property
    def num_channels(self) -> int:
        return self._num_channels

    @property
    def total_samples(self) -> int:
        return self._total_samples

    def append(self, pcm_bytes: bytes, sample_rate: int, num_channels: int = 1) -> None:
        if not pcm_bytes or sample_rate <= 0 or num_channels <= 0:
            return
        if self._sample_rate is not None and (
            sample_rate != self._sample_rate or num_channels != self._num_channels
        ):
            # Reset buffer if stream format changes mid-turn.
            self.clear()
        self._sample_rate = sample_rate
        self._num_channels = num_channels

        bytes_per_sample_frame = 2 * num_channels
        samples = len(pcm_bytes) // bytes_per_sample_frame
        if samples <= 0:
            return

        self._chunks.append(pcm_bytes)
        self._total_samples += samples

        max_samples = int((self._max_duration_ms / 1000.0) * sample_rate)
        while self._total_samples > max_samples and self._chunks:
            dropped = self._chunks.popleft()
            self._total_samples -= len(dropped) // bytes_per_sample_frame

    def take_bytes(self) -> tuple[bytes, int, int]:
        """Return accumulated PCM bytes, sample_rate, num_channels and reset the buffer."""
        data = b"".join(self._chunks)
        sr = self._sample_rate or 16000
        ch = self._num_channels
        self.clear()
        return data, sr, ch

    def clear(self) -> None:
        self._chunks.clear()
        self._total_samples = 0
        self._sample_rate = None
        self._num_channels = 1


class AcousticAnalyzer:
    """Extracts objective acoustic observations from PCM or float audio."""

    def __init__(self, config: AcousticConfig | None = None) -> None:
        self._cfg = config or AcousticConfig()

    @property
    def config(self) -> AcousticConfig:
        return self._cfg

    def analyze(
        self,
        audio: bytes | bytearray | memoryview | np.ndarray | None,
        sample_rate: int,
        *,
        num_channels: int = 1,
        word_count: int | None = None,
    ) -> AcousticObservation:
        """Analyze an audio buffer safely, never raising into the caller."""
        try:
            return self._analyze_impl(
                audio, sample_rate, num_channels=num_channels, word_count=word_count
            )
        except Exception as error:
            logger.warning("acoustic analysis failed safely: %s", type(error).__name__)
            sr = sample_rate if sample_rate > 0 else self._cfg.analysis_sample_rate
            return AcousticObservation(analysis_quality="insufficient", sample_rate=sr)

    def _analyze_impl(
        self,
        audio: bytes | bytearray | memoryview | np.ndarray | None,
        sample_rate: int,
        *,
        num_channels: int,
        word_count: int | None,
    ) -> AcousticObservation:
        if sample_rate not in self._cfg.supported_sample_rates or num_channels <= 0:
            return AcousticObservation(
                analysis_quality="insufficient",
                sample_rate=sample_rate if sample_rate > 0 else self._cfg.analysis_sample_rate,
            )

        samples = self._to_mono_float32(audio, num_channels)
        if samples is None or samples.size == 0:
            return AcousticObservation(analysis_quality="insufficient", sample_rate=sample_rate)

        duration_ms = (samples.size / sample_rate) * 1000.0
        if duration_ms < self._cfg.min_audio_duration_ms:
            return AcousticObservation(
                duration_ms=round(duration_ms, 2),
                analysis_quality="insufficient",
                sample_rate=sample_rate,
            )

        # Resample to internal analysis rate (16 kHz) without mutating caller data.
        target_sr = self._cfg.analysis_sample_rate
        if sample_rate != target_sr:
            samples = self._resample(samples, sample_rate, target_sr)

        frame_len = max(1, int((self._cfg.frame_length_ms / 1000.0) * target_sr))
        hop_len = max(1, int((self._cfg.frame_hop_ms / 1000.0) * target_sr))

        if samples.size < frame_len:
            return AcousticObservation(
                duration_ms=round(duration_ms, 2),
                analysis_quality="insufficient",
                sample_rate=sample_rate,
            )

        frames = self._frame_signal(samples, frame_len, hop_len)
        rms_per_frame = np.sqrt(np.mean(frames * frames, axis=1))
        rms_mean = float(np.mean(rms_per_frame))
        rms_var = float(np.var(rms_per_frame))

        active_mask = rms_per_frame >= self._cfg.silence_rms_threshold
        active_count = int(np.sum(active_mask))
        total_frames = int(rms_per_frame.size)

        speech_duration_ms = min(duration_ms, active_count * self._cfg.frame_hop_ms)
        silence_duration_ms = max(0.0, duration_ms - speech_duration_ms)

        pause_count, avg_pause_ms, longest_pause_ms = self._detect_pauses(active_mask)

        pitches = self._extract_pitch_frames(frames, active_mask, target_sr)
        voiced_ratio = float(len(pitches) / total_frames) if total_frames > 0 else 0.0

        pitch_mean = pitch_median = pitch_std = pitch_range = None
        if len(pitches) >= 2:
            arr = np.asarray(pitches, dtype=np.float64)
            pitch_mean = round(float(np.mean(arr)), 2)
            pitch_median = round(float(np.median(arr)), 2)
            pitch_std = round(float(np.std(arr)), 2)
            pitch_range = round(float(np.max(arr) - np.min(arr)), 2)

        speaking_rate_wpm: float | None = None
        if (
            word_count is not None
            and word_count > 0
            and speech_duration_ms >= self._cfg.min_audio_duration_ms
        ):
            speaking_rate_wpm = round(word_count / (speech_duration_ms / 60000.0), 1)

        quality: str = "good" if pitch_mean is not None else "partial"

        return AcousticObservation(
            duration_ms=round(duration_ms, 2),
            speech_duration_ms=round(speech_duration_ms, 2),
            silence_duration_ms=round(silence_duration_ms, 2),
            speaking_rate_wpm=speaking_rate_wpm,
            rms_energy_mean=round(rms_mean, 6),
            rms_energy_variance=round(rms_var, 6),
            pitch_mean_hz=pitch_mean,
            pitch_median_hz=pitch_median,
            pitch_std_hz=pitch_std,
            pitch_range_hz=pitch_range,
            voiced_frame_ratio=round(voiced_ratio, 4),
            pause_count=pause_count,
            average_pause_duration_ms=avg_pause_ms,
            longest_pause_duration_ms=longest_pause_ms,
            analysis_quality=quality,  # type: ignore[arg-type]
            sample_rate=sample_rate,
        )

    @staticmethod
    def _to_mono_float32(
        audio: bytes | bytearray | memoryview | np.ndarray | None,
        num_channels: int,
    ) -> np.ndarray | None:
        if audio is None:
            return None
        if isinstance(audio, (bytes, bytearray, memoryview)):
            raw = bytes(audio)
            usable = len(raw) - (len(raw) % (2 * num_channels))
            if usable <= 0:
                return None
            arr = np.frombuffer(raw[:usable], dtype=np.int16).astype(np.float32) / 32768.0
        elif isinstance(audio, np.ndarray):
            if audio.size == 0:
                return None
            if np.issubdtype(audio.dtype, np.integer):
                arr = audio.astype(np.float32) / 32768.0
            else:
                arr = audio.astype(np.float32, copy=True)
            if not np.all(np.isfinite(arr)):
                arr = np.nan_to_num(arr, nan=0.0, posinf=0.0, neginf=0.0)
        else:
            return None

        if num_channels > 1:
            if arr.ndim == 1:
                usable = arr.size - (arr.size % num_channels)
                if usable <= 0:
                    return None
                arr = arr[:usable].reshape(-1, num_channels).mean(axis=1)
            else:
                arr = arr.mean(axis=1)
        elif arr.ndim > 1:
            arr = arr.reshape(-1)
        return np.clip(arr, -1.0, 1.0)

    @staticmethod
    def _resample(samples: np.ndarray, src_sr: int, dst_sr: int) -> np.ndarray:
        if src_sr == dst_sr or samples.size == 0:
            return samples
        # Anti-alias box filter when downsampling before linear interpolation.
        if src_sr > dst_sr:
            ratio = int(round(src_sr / dst_sr))
            if ratio > 1 and samples.size >= ratio:
                usable = samples.size - (samples.size % ratio)
                if src_sr % dst_sr == 0:
                    return samples[:usable].reshape(-1, ratio).mean(axis=1).astype(np.float32)
        dst_len = max(1, int(round(samples.size * dst_sr / src_sr)))
        x_old = np.linspace(0.0, 1.0, num=samples.size, endpoint=False)
        x_new = np.linspace(0.0, 1.0, num=dst_len, endpoint=False)
        return np.interp(x_new, x_old, samples).astype(np.float32)

    @staticmethod
    def _frame_signal(samples: np.ndarray, frame_len: int, hop_len: int) -> np.ndarray:
        num_frames = 1 + (samples.size - frame_len) // hop_len
        strides = (samples.strides[0] * hop_len, samples.strides[0])
        return np.lib.stride_tricks.as_strided(
            samples, shape=(num_frames, frame_len), strides=strides
        ).copy()

    def _detect_pauses(
        self, active_mask: np.ndarray
    ) -> tuple[int, float | None, float | None]:
        """Count silent gaps >= min_pause_duration_ms bounded by speech."""
        active_indices = np.flatnonzero(active_mask)
        if active_indices.size < 2:
            return 0, None, None

        first_speech = int(active_indices[0])
        last_speech = int(active_indices[-1])
        interior = active_mask[first_speech : last_speech + 1]

        pauses_ms: list[float] = []
        silent_run = 0
        for is_active in interior:
            if not is_active:
                silent_run += 1
            else:
                if silent_run > 0:
                    dur = silent_run * self._cfg.frame_hop_ms
                    if dur >= self._cfg.min_pause_duration_ms:
                        pauses_ms.append(dur)
                    silent_run = 0

        if not pauses_ms:
            return 0, None, None
        avg_ms = round(sum(pauses_ms) / len(pauses_ms), 2)
        longest_ms = round(max(pauses_ms), 2)
        return len(pauses_ms), avg_ms, longest_ms

    def _extract_pitch_frames(
        self, frames: np.ndarray, active_mask: np.ndarray, sample_rate: int
    ) -> list[float]:
        # Search down to 1200 Hz so high-frequency tones are caught at their true period
        # instead of aliasing onto a subharmonic inside [min_pitch_hz, max_pitch_hz].
        search_min_lag = max(2, int(sample_rate / 1200.0))
        max_lag = min(frames.shape[1] // 2, int(sample_rate / self._cfg.min_pitch_hz))
        if max_lag <= search_min_lag:
            return []

        n = frames.shape[1]
        window = np.hanning(n).astype(np.float32)
        n_fft = 1 << (2 * n - 1).bit_length()
        pitches: list[float] = []

        for idx in np.flatnonzero(active_mask):
            frame = (frames[idx] - np.mean(frames[idx])) * window
            energy = float(np.dot(frame, frame))
            if energy <= 1e-8:
                continue

            # Fast normalized autocorrelation via FFT
            spec = np.fft.rfft(frame, n=n_fft)
            acf = np.fft.irfft(spec * np.conj(spec), n=n_fft)[: max_lag + 1]
            # Prefix/suffix cumulative energy for exact lag normalization
            sq = frame * frame
            cum = np.concatenate(([0.0], np.cumsum(sq, dtype=np.float64)))
            lags = np.arange(search_min_lag, max_lag + 1)
            e_a = cum[n - lags]
            e_b = cum[n] - cum[lags]
            denom = np.sqrt(np.maximum(e_a * e_b, 1e-12))
            corrs = (acf[search_min_lag : max_lag + 1] / denom).astype(np.float32)

            max_corr = float(np.max(corrs))
            if max_corr < self._cfg.pitch_voicing_threshold:
                continue

            # Pick the first local peak >= 90% of max_corr to avoid octave-halving.
            threshold = max(self._cfg.pitch_voicing_threshold, 0.9 * max_corr)
            best_idx = int(np.argmax(corrs))
            for k in range(1, corrs.size - 1):
                if corrs[k] >= threshold and corrs[k] >= corrs[k - 1] and corrs[k] >= corrs[k + 1]:
                    best_idx = k
                    break

            refined_lag = float(search_min_lag + best_idx)
            if 0 < best_idx < corrs.size - 1:
                y0, y1, y2 = corrs[best_idx - 1], corrs[best_idx], corrs[best_idx + 1]
                d = 2.0 * (y0 - 2.0 * y1 + y2)
                if abs(d) > 1e-6:
                    refined_lag += float(y0 - y2) / d

            f0 = sample_rate / refined_lag
            if self._cfg.min_pitch_hz <= f0 <= self._cfg.max_pitch_hz:
                pitches.append(float(f0))

        return pitches


class AsyncAcousticProcessor:
    """Bounded background worker for non-blocking acoustic analysis per voice session."""

    def __init__(
        self,
        analyzer: AcousticAnalyzer | None = None,
        on_observation: Callable[[str, AcousticObservation], Any] | None = None,
    ) -> None:
        self._analyzer = analyzer or AcousticAnalyzer()
        self._cfg = self._analyzer.config
        self._on_observation = on_observation
        self._queue: asyncio.Queue[tuple[str, bytes, int, int, int | None]] = asyncio.Queue(
            maxsize=self._cfg.max_queue_size
        )
        self._seen_ids: deque[str] = deque(maxlen=128)
        self._worker: asyncio.Task[None] | None = None
        self.latest_observation: AcousticObservation | None = None

        # Operational metrics (non-sensitive)
        self.processed_count = 0
        self.dropped_count = 0
        self.timeout_count = 0
        self.error_count = 0
        self.last_processing_ms: float | None = None
        self.max_processing_ms: float = 0.0

    def start(self) -> None:
        if self._worker is None or self._worker.done():
            self._worker = asyncio.create_task(self._run())

    def submit(
        self,
        turn_id: str,
        pcm_bytes: bytes,
        sample_rate: int,
        num_channels: int = 1,
        word_count: int | None = None,
    ) -> bool:
        """Enqueue a finalized turn buffer without blocking. Returns False if dropped/duplicate."""
        if not turn_id or not pcm_bytes:
            return False
        if turn_id in self._seen_ids:
            return False
        self._seen_ids.append(turn_id)

        if self._queue.full():
            try:
                self._queue.get_nowait()
                self._queue.task_done()
                self.dropped_count += 1
            except asyncio.QueueEmpty:
                pass
        try:
            self._queue.put_nowait((turn_id, pcm_bytes, sample_rate, num_channels, word_count))
            return True
        except asyncio.QueueFull:
            self.dropped_count += 1
            return False

    async def close(self, timeout: float = 1.0) -> None:
        if self._worker is None:
            return
        try:
            await asyncio.wait_for(self._queue.join(), timeout=timeout)
        except (asyncio.TimeoutError, Exception):
            pass
        self._worker.cancel()
        try:
            await self._worker
        except asyncio.CancelledError:
            pass
        self._worker = None

    async def _run(self) -> None:
        loop = asyncio.get_running_loop()
        while True:
            turn_id, pcm_bytes, sample_rate, num_channels, word_count = await self._queue.get()
            started = time.perf_counter()
            try:
                obs = await asyncio.wait_for(
                    loop.run_in_executor(
                        None,
                        lambda: self._analyzer.analyze(
                            pcm_bytes,
                            sample_rate,
                            num_channels=num_channels,
                            word_count=word_count,
                        ),
                    ),
                    timeout=self._cfg.analysis_timeout_s,
                )
                elapsed_ms = (time.perf_counter() - started) * 1000.0
                self.last_processing_ms = round(elapsed_ms, 2)
                self.max_processing_ms = max(self.max_processing_ms, self.last_processing_ms)
                self.processed_count += 1
                self.latest_observation = obs
                logger.info(
                    "acoustic_analysis turn=%s quality=%s duration_ms=%.1f proc_ms=%.2f",
                    turn_id,
                    obs.analysis_quality,
                    obs.duration_ms,
                    elapsed_ms,
                )
                if self._on_observation is not None:
                    res = self._on_observation(turn_id, obs)
                    if asyncio.iscoroutine(res):
                        await res
            except asyncio.TimeoutError:
                self.timeout_count += 1
                logger.warning("acoustic_analysis timeout turn=%s", turn_id)
            except asyncio.CancelledError:
                raise
            except Exception as error:
                self.error_count += 1
                logger.warning(
                    "acoustic_analysis error turn=%s err=%s", turn_id, type(error).__name__
                )
            finally:
                self._queue.task_done()
