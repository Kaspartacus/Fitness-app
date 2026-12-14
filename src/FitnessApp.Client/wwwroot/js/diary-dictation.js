window.fitnessDiaryDictation = (() => {
    const sampleRate = 16000;
    const maxSeconds = 60;
    let active;

    function stopHardware(capture) {
        clearTimeout(capture.timer);
        if (capture.recorder?.state === 'recording') capture.recorder.stop();
        capture.stream?.getTracks().forEach(track => track.stop());
    }

    function cancel(key) {
        const capture = active;
        if (!capture || capture.key !== key) return;
        active = undefined;
        stopHardware(capture);
        capture.chunks.length = 0;
        capture.complete?.(null);
    }

    function interrupt(capture) {
        if (active !== capture) return;
        cancel(capture.key);
        capture.callback.invokeMethodAsync('DiaryDictationInterrupted').catch(() => {});
    }

    async function start(key, root, callback) {
        if (!navigator.mediaDevices?.getUserMedia || !window.MediaRecorder || !window.OfflineAudioContext)
            return 'unsupported';
        if (active || root.hidden || document.hidden || !root.isConnected) return 'interrupted';

        const capture = { key, root, callback, chunks: [] };
        active = capture;
        try {
            capture.stream = await navigator.mediaDevices.getUserMedia({ audio: true });
            if (active !== capture || root.hidden || document.hidden || !root.isConnected) {
                stopHardware(capture);
                if (active === capture) cancel(key);
                return 'interrupted';
            }

            const recorder = new MediaRecorder(capture.stream);
            capture.recorder = recorder;
            capture.recorded = new Promise(resolve => { capture.complete = resolve; });
            recorder.ondataavailable = event => {
                if (active === capture && event.data.size) capture.chunks.push(event.data);
            };
            recorder.onstop = () => {
                const blob = active === capture && capture.chunks.length > 0
                    ? new Blob(capture.chunks, { type: recorder.mimeType }) : null;
                capture.chunks.length = 0;
                capture.complete(blob);
            };
            recorder.onerror = () => interrupt(capture);
            for (const track of capture.stream.getAudioTracks()) track.onended = () => interrupt(capture);
            recorder.start();
            capture.timer = setTimeout(() => {
                if (active !== capture) return;
                stopHardware(capture);
                callback.invokeMethodAsync('FinishDiaryDictation').catch(() => {
                    if (active === capture) cancel(key);
                });
            }, maxSeconds * 1000);
            return 'recording';
        } catch (error) {
            if (active === capture) cancel(key);
            return error?.name === 'NotAllowedError' ? 'denied' : 'unavailable';
        }
    }

    async function finish(key) {
        const capture = active;
        if (!capture || capture.key !== key) return null;
        stopHardware(capture);
        try {
            const blob = await capture.recorded;
            if (!blob || active !== capture) return null;

            const decoder = new OfflineAudioContext(1, 1, sampleRate);
            const decoded = await decoder.decodeAudioData(await blob.arrayBuffer());
            if (active !== capture || capture.root.hidden || document.hidden) return null;
            // A single channel at the target rate. Web Audio mixes stereo inputs down to mono.
            const frames = Math.min(decoded.length, sampleRate * maxSeconds);
            if (!frames) return null;
            const context = new OfflineAudioContext(1, frames, sampleRate);
            const input = context.createBufferSource();
            input.buffer = decoded;
            input.connect(context.destination);
            input.start();
            const audio = (await context.startRendering()).getChannelData(0);
            if (active !== capture || capture.root.hidden || document.hidden) return null;
            const pcm = new Uint8Array(audio.length * 2);
            const view = new DataView(pcm.buffer);
            for (let index = 0; index < audio.length; index++) {
                const sample = Math.max(-1, Math.min(1, audio[index]));
                view.setInt16(index * 2, sample < 0 ? sample * 32768 : sample * 32767, true);
            }
            return pcm;
        } finally {
            if (active === capture) cancel(key);
        }
    }

    document.addEventListener('visibilitychange', () => {
        if (document.hidden && active) interrupt(active);
    });

    return { start, finish, cancel };
})();
