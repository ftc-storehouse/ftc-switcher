import { MICROS_PER_SECOND } from './dawnPerformance.js';

export const MAX_MASTER_FRAME_US = 1_000_000; // 1.0s extreme-suspend guard only (never 33ms!)

/**
 * Separates three distinct clocks for StageHost:
 * 1. Real master clock (`realDeltaUs` / `realDtSec`): integer microseconds from wall clock,
 *    never truncated to 33ms, so R (2.92s impact / 5.20s end) and Q stay exact even on slow frames.
 * 2. Stepped bone sampling cadence (`steppedAnimationEnabled` / `steppedAnimationFps`):
 *    exact rational microsecond grid (`floor(clockUs * fps / 1_000_000)`), passing the full
 *    unclamped step duration to VrmStageAnimator so 12fps stepped motion runs at exact 1.0x speed.
 * 3. Physics substepping: handled inside VrmStageAnimator (`<= 1/60s` per substep).
 */
export class StageFrameStepper {
  constructor(initialNowMs = 0) {
    this.lastFrameUs = Math.round((Number(initialNowMs) || 0) * 1000);
    this.totalElapsedUs = 0;
    this.boneClockUs = 0;
    this.lastBoneSampleUs = 0;
    this.lastBoneStepIndex = 0;
    this.boneStepCount = 0;
    this._wasStepped = false;
  }

  resetClock(nowMs) {
    this.lastFrameUs = Math.round((Number(nowMs) || 0) * 1000);
  }

  resetSteppedAccumulator() {
    this.boneClockUs = 0;
    this.lastBoneSampleUs = 0;
    this.lastBoneStepIndex = 0;
  }

  /**
   * Advances the real master clock using integer microsecond deltas derived from `nowMs`.
   * Returns `{ rawIntervalMs, realDeltaUs, realDtSec, totalElapsedSec }`.
   */
  advanceMasterClock(nowMs) {
    const nowUs = Math.round((Number(nowMs) || 0) * 1000);
    const rawDeltaUs = nowUs - this.lastFrameUs;
    this.lastFrameUs = nowUs;

    const clampedUs = Math.max(0, Math.min(MAX_MASTER_FRAME_US, rawDeltaUs));
    const rawIntervalMs = Math.max(0.5, rawDeltaUs / 1000);
    this.totalElapsedUs += clampedUs;

    return {
      rawIntervalMs,
      realDeltaUs: clampedUs,
      realDtSec: clampedUs / MICROS_PER_SECOND,
      totalElapsedSec: this.totalElapsedUs / MICROS_PER_SECOND,
    };
  }

  /**
   * Computes whether the skeleton should sample on this frame and the exact unclamped timeline
   * step duration `stepDtSec` (plus smear `holdSec` elapsed since the last stepped sample).
   */
  evaluateBoneSampling(realDeltaUs, steppedEnabled, steppedFps = 12) {
    const isStepped = Boolean(steppedEnabled);
    if (isStepped !== this._wasStepped) {
      this._wasStepped = isStepped;
      this.resetSteppedAccumulator();
    }

    if (!isStepped) {
      this.boneStepCount += 1;
      return {
        shouldStep: true,
        stepDtSec: realDeltaUs / MICROS_PER_SECOND,
        holdSec: 0,
      };
    }

    const fps = Math.max(1, Math.min(60, Math.round(Number(steppedFps) || 12)));
    this.boneClockUs += realDeltaUs;
    const stepIndex = Math.floor((this.boneClockUs * fps) / MICROS_PER_SECOND);

    if (stepIndex > this.lastBoneStepIndex) {
      const targetSampleUs = Math.round((stepIndex * MICROS_PER_SECOND) / fps);
      const stepDeltaUs = Math.max(0, targetSampleUs - this.lastBoneSampleUs);
      this.lastBoneSampleUs = targetSampleUs;
      this.lastBoneStepIndex = stepIndex;
      this.boneStepCount += 1;
      return {
        shouldStep: true,
        stepDtSec: stepDeltaUs / MICROS_PER_SECOND,
        holdSec: Math.max(0, (this.boneClockUs - this.lastBoneSampleUs) / MICROS_PER_SECOND),
      };
    }

    if (this.boneStepCount === 0) {
      // Sample initial t=0 pose once without introducing artificial time drift.
      this.boneStepCount += 1;
      return {
        shouldStep: true,
        stepDtSec: 0,
        holdSec: Math.max(0, this.boneClockUs / MICROS_PER_SECOND),
      };
    }

    return {
      shouldStep: false,
      stepDtSec: 0,
      holdSec: Math.max(0, (this.boneClockUs - this.lastBoneSampleUs) / MICROS_PER_SECOND),
    };
  }

  /**
   * Executes one deterministic simulation tick in the required invariant order:
   * 1) Real master clock + performance director advance
   * 2) Skeleton update (native or stepped cadence, unclamped timeline dt + physics substeps)
   * 3) Post-skeleton attachments & katana blade-tip trail sampling (strictly after bones update!)
   */
  tick({
    nowMs,
    steppedAnimationEnabled = false,
    steppedAnimationFps = 12,
    onStepPerformance,
    onStepSkeleton,
    onUpdateAttachmentsPostSkeleton,
  }) {
    const clock = this.advanceMasterClock(nowMs);
    const bone = this.evaluateBoneSampling(clock.realDeltaUs, steppedAnimationEnabled, steppedAnimationFps);

    const perfSample = onStepPerformance
      ? onStepPerformance(clock.realDeltaUs, clock.realDtSec, clock.totalElapsedSec, bone.holdSec)
      : null;

    if (bone.shouldStep && onStepSkeleton) {
      onStepSkeleton(bone.stepDtSec, perfSample, clock);
    }

    if (onUpdateAttachmentsPostSkeleton) {
      onUpdateAttachmentsPostSkeleton(clock.realDtSec, clock.totalElapsedSec, perfSample);
    }

    return { clock, bone, perfSample };
  }
}
