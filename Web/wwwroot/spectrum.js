window.spectrum = (() => {
    const events = new AbortController();
    const options = { signal: events.signal };
    const pressed = new Set();
    const pending = new Set();
    const touches = new Map();
    const latched = new Set();
    const shifts = [0, 36];
    const pins = new Map([
        ["ShiftLeft", 0], ["ShiftRight", 36], ["Enter", 30], ["NumpadEnter", 30], ["Space", 35],
        ["ArrowLeft", 40], ["ArrowRight", 41], ["ArrowUp", 42], ["ArrowDown", 43], ["Backspace", 44]
    ]);
    // Five bits per ULA half-row, in ascending bit order.
    const rows = [" ZXCV", "ASDFG", "QWERT", "12345", "09876", "POIUY", " LKJH", "  MNB"];
    [...rows.join("")].forEach((key, pin) => {
        if (key !== " ") pins.set((/\d/.test(key) ? "Digit" : "Key") + key, pin);
    });

    let app, screen, keys, animation, nextFrame, paused, accelerated;
    const fastTape = new MessageChannel();
    let audio, nextSample = 0;
    const queued = new Set();

    function unlockAudio() {
        if (!window.AudioContext) return;
        audio ??= new AudioContext({ latencyHint: "interactive" });
        if (audio.state !== "running") audio.resume();
    }

    function sound(samples) {
        if (audio?.state !== "running") return;
        const buffer = audio.createBuffer(1, samples.length / 4, 44100);
        samples.copyTo(new Uint8Array(buffer.getChannelData(0).buffer));
        const source = audio.createBufferSource();
        source.buffer = buffer;
        source.connect(audio.destination);
        queued.add(source);
        source.onended = () => queued.delete(source);
        if (nextSample <= audio.currentTime) nextSample = audio.currentTime + 0.04;
        source.start(nextSample);
        nextSample += buffer.duration;
    }

    function clearAudio() {
        for (const source of queued) source.stop();
        queued.clear();
        nextSample = 0;
    }

    function updateInput() {
        const active = new Set(latched);
        for (const code of pressed) active.add(pins.get(code));
        for (const code of pending) active.add(pins.get(code));
        for (const touch of touches.values()) active.add(touch.pin);
        const lit = app.invokeMethod("Input", [...active].filter(pin => pin < 40),
            active.has(40), active.has(41), active.has(42), active.has(43), active.has(44));
        for (const key of keys) key.classList.toggle("held", lit.includes(+key.dataset.pin));
    }

    function releaseTouches() {
        touches.clear();
        latched.clear();
        updateInput();
    }

    function releaseAll() {
        pressed.clear();
        pending.clear();
        releaseTouches();
    }

    function keyDown(event) {
        if (event.ctrlKey || event.metaKey || event.altKey || !pins.has(event.code)) return;
        if (event.target.closest("input,select,button,dialog")) return;
        event.preventDefault();
        if (!event.repeat) {
            pressed.add(event.code);
            if (!paused) pending.add(event.code);
            updateInput();
        }
    }

    function touchDown(event) {
        if (!event.target.hasAttribute("data-pin") || event.button !== 0) return;
        event.preventDefault();
        document.activeElement.blur();
        event.target.setPointerCapture(event.pointerId);
        const pin = +event.target.dataset.pin;
        const shift = shifts.includes(pin);
        let chord = false;
        for (const other of touches.values()) {
            if (!shift || !shifts.includes(other.pin)) other.chord = chord = true;
        }
        touches.set(event.pointerId, { pin, chord, scanned: false });
        updateInput();
    }

    function touchUp(event) {
        const touch = touches.get(event.pointerId);
        if (!touch) return;
        if (event.type === "pointercancel") {
            touches.delete(event.pointerId);
            latched.clear();
        } else if (shifts.includes(touch.pin) && !touch.chord) {
            touches.delete(event.pointerId);
            if (latched.has(touch.pin)) latched.delete(touch.pin);
            else latched.add(touch.pin);
        } else {
            // Keep quick taps on the matrix until the ROM has had a frame to scan them.
            touch.released = true;
            if (!touch.scanned && !paused) return;
            releaseKey(event.pointerId, touch);
        }
        updateInput();
    }

    function releaseKey(id, touch) {
        touches.delete(id);
        if (!shifts.includes(touch.pin)) latched.clear();
    }

    function tick(now) {
        if (!paused && (accelerated || now >= nextFrame)) {
            const frames = accelerated ? 1 : Math.min(3, 1 + Math.floor((now - nextFrame) / 20));
            nextFrame = accelerated || now - nextFrame > 60 ? now + 20 : nextFrame + frames * 20;
            accelerated = app.invokeMethod("Frame", frames);
            // A physical key can also arrive and be released within one 20 ms frame.
            if (pending.size) {
                pending.clear();
                updateInput();
            }
            for (const [id, touch] of touches) {
                touch.scanned = true;
                if (touch.released) {
                    releaseKey(id, touch);
                    updateInput();
                }
            }
        }
        // Yield to input between fast tape bursts without waiting for a display refresh.
        if (accelerated && !paused && !document.hidden)
            fastTape.port2.postMessage(null);
        else
            animation = requestAnimationFrame(tick);
    }

    function start(reference) {
        app = reference;
        fastTape.port1.onmessage = () => tick(performance.now());
        const canvas = document.querySelector("canvas");
        screen = createScreen(canvas);
        canvas.addEventListener("webglcontextlost", event => event.preventDefault(), options);
        canvas.addEventListener("webglcontextrestored", () => screen = createScreen(canvas), options);
        const keyboard = document.querySelector(".keyboard");
        const library = document.querySelector(".library");
        library.addEventListener("cancel", event => {
            event.preventDefault();
            library.querySelector(".close").click();
        }, options);
        keys = keyboard.querySelectorAll("[data-pin]");
        keyboard.addEventListener("pointerdown", touchDown, options);
        keyboard.addEventListener("pointerup", touchUp, options);
        keyboard.addEventListener("pointercancel", touchUp, options);
        window.addEventListener("pointerdown", unlockAudio, options);
        window.addEventListener("keydown", unlockAudio, options);
        window.addEventListener("keydown", keyDown, options);
        window.addEventListener("keyup", event => {
            if (pressed.delete(event.code)) updateInput();
        }, options);
        window.addEventListener("blur", releaseAll, options);
        document.addEventListener("visibilitychange", () => {
            clearAudio();
            nextFrame = performance.now();
        }, options);
        // Return typing to the Spectrum after using the panel with a mouse.
        document.addEventListener("click", event => {
            if (event.detail && !event.target.closest("dialog") && event.target.closest("button,input"))
                document.activeElement.blur();
        }, options);
        document.addEventListener("change", event => {
            if (!event.target.closest("dialog")) event.target.blur();
        }, options);
        nextFrame = performance.now();
        animation = requestAnimationFrame(tick);
        return screen.accelerated;
    }

    function pause(value) {
        paused = value;
        nextFrame = performance.now();
        clearAudio();
        releaseAll();
    }

    function openLibrary(dialog) {
        pause(true);
        dialog.showModal();
        dialog.querySelector("input").select();
    }

    function closeLibrary(dialog, wasPaused) {
        dialog.close();
        document.activeElement.blur();
        pause(wasPaused);
    }

    function stop() {
        events.abort();
        fastTape.port1.close();
        fastTape.port2.close();
        cancelAnimationFrame(animation);
        audio?.close();
    }

    return { start, pause, stop, releaseTouches, updateInput, draw: frame => screen.draw(frame), sound,
        openLibrary, closeLibrary, libraryApi: () => document.querySelector('meta[name="spectrum-library"]')?.content };
})();
