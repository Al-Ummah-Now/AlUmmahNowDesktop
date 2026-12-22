// What a viewer sees and hears, read from the decoded picture and sound of the QA watch page (scripts/try-go-live.py).
// The picture is tests/Studio.Trial.Camera/picture.h: 40 cells hold the camera's clock.
() => {
  const video = document.querySelector('[data-testid="live-watch"] video');
  const mode = document.querySelector('[data-testid="live-watch"]')?.getAttribute('data-mode') ?? null;
  if (!video) return { mode };
  const now = Date.now();
  const answer = {
    mode, now, at: video.currentTime, paused: video.paused, muted: video.muted, ready: video.readyState,
    width: video.videoWidth, height: video.videoHeight, error: video.error?.code ?? null,
    blob: video.currentSrc.startsWith('blob:'),
    ahead: video.buffered.length ? video.buffered.end(video.buffered.length - 1) - video.currentTime : 0,
    dropped: video.getVideoPlaybackQuality().droppedVideoFrames, frames: video.getVideoPlaybackQuality().totalVideoFrames,
  };
  if (!video.videoWidth) return answer;
  const page = (window.trial ??= { canvas: Object.assign(document.createElement('canvas'), { width: 1280, height: 720 }) });
  const pen = page.canvas.getContext('2d', { willReadFrequently: true });
  pen.drawImage(video, 0, 0, 1280, 720);
  const row = pen.getImageData(0, 624, 1280, 1).data;
  let code = 0n;
  for (let i = 0; i < 40; i++) code = code << 1n | (row[(160 + i * 24 + 12) * 4 + 1] > 128 ? 1n : 0n);
  const value = Number(code >> 8n);
  const check = (value ^ value >>> 8 ^ value >>> 16 ^ value >>> 24 ^ 0xa5) & 255;
  if (check === Number(code & 255n)) {
    const turn = 2 ** 32 * 10;
    answer.clock = value * 10 + Math.round((now - value * 10) / turn) * turn;
    answer.delay = (now - answer.clock) / 1000;
  }
  const [red, green, blue] = pen.getImageData(40, 40, 1, 1).data;
  answer.camera = blue > green + 20 ? 1 : green > blue + 5 ? 2 : 0;
  answer.back = [red, green, blue];
  if (page.video !== video) {
    page.video = video;
    page.audio = new AudioContext();
    page.ear = page.audio.createAnalyser();
    page.ear.fftSize = 4096;
    page.audio.createMediaElementSource(video).connect(page.ear).connect(page.audio.destination);
  }
  if (page.audio.state !== 'running') void page.audio.resume();
  const wave = new Float32Array(page.ear.fftSize), tones = new Float32Array(page.ear.frequencyBinCount);
  page.ear.getFloatTimeDomainData(wave);
  page.ear.getFloatFrequencyData(tones);
  answer.level = Math.sqrt(wave.reduce((sum, s) => sum + s * s, 0) / wave.length);
  answer.tone = tones.indexOf(Math.max(...tones)) * page.audio.sampleRate / page.ear.fftSize;
  return answer;
}
