import { Terminal } from "../../lib/xterm/xterm.mjs";
import { FitAddon } from "../../lib/xterm/addon-fit.mjs";

// Kept per browser tab, so a reload or coming back to the page continues the same shell.
const sessionKey = "terminal-session";

// Close codes of TerminalSession.
const takenOver = 4000;
const ended = 4001;

// The shell waits when much more output than this is not shown yet, see UnacknowledgedLimit in TerminalSession.
const acknowledgeEvery = 64 * 1024;

const maxReconnectDelay = 10000;

const theme = {
    background: "#0d1117",
    foreground: "#c9d1d9",
    cursor: "#c9d1d9",
    cursorAccent: "#0d1117",
    selectionBackground: "#264f78",
    black: "#484f58",
    red: "#ff7b72",
    green: "#3fb950",
    yellow: "#d29922",
    blue: "#58a6ff",
    magenta: "#bc8cff",
    cyan: "#39c5cf",
    white: "#b1bac4",
    brightBlack: "#6e7681",
    brightRed: "#ffa198",
    brightGreen: "#56d364",
    brightYellow: "#e3b341",
    brightBlue: "#79c0ff",
    brightMagenta: "#d2a8ff",
    brightCyan: "#56d4dd",
    brightWhite: "#f0f6fc"
};

export function openTerminal(element, strings) {
    return new HostTerminal(element, strings);
}

class HostTerminal {
    #strings;
    #terminal;
    #resizeObserver;
    #socket;
    #encoder = new TextEncoder();
    #reconnectTimer;
    #reconnectDelay = 0;
    #shown = 0;
    #replaying = false;
    #waitsForEnter = false;
    #disposed = false;

    constructor(element, strings) {
        this.#strings = strings;
        this.#terminal = new Terminal({
            cursorBlink: true,
            fontFamily: "ui-monospace, 'Cascadia Code', Consolas, 'DejaVu Sans Mono', monospace",
            fontSize: 13,
            scrollback: 5000,
            theme
        });

        const fit = new FitAddon();
        this.#terminal.loadAddon(fit);
        this.#terminal.open(element);
        this.#terminal.textarea.setAttribute("aria-label", strings.input);
        fit.fit();

        this.#terminal.attachCustomKeyEventHandler(event => this.#handleKey(event));
        this.#terminal.onData(data => this.#handleInput(data));
        this.#terminal.onBinary(data => this.#send(Uint8Array.from(data, x => x.charCodeAt(0))));
        this.#terminal.onResize(({ cols, rows }) => this.#send(JSON.stringify({ columns: cols, rows })));

        this.#resizeObserver = new ResizeObserver(() => fit.fit());
        this.#resizeObserver.observe(element);
        document.addEventListener("visibilitychange", this.#reconnectWhenVisible);

        this.#connect();
    }

    dispose() {
        this.#disposed = true;
        clearTimeout(this.#reconnectTimer);
        document.removeEventListener("visibilitychange", this.#reconnectWhenVisible);
        this.#resizeObserver.disconnect();
        this.#socket?.close();
        this.#terminal.dispose();
    }

    #connect() {
        clearTimeout(this.#reconnectTimer);
        this.#reconnectTimer = undefined;
        this.#waitsForEnter = false;

        const url = new URL("terminal", document.baseURI);
        url.protocol = url.protocol === "https:" ? "wss:" : "ws:";
        url.searchParams.set("columns", this.#terminal.cols);
        url.searchParams.set("rows", this.#terminal.rows);
        const session = sessionStorage.getItem(sessionKey);
        if (session) {
            url.searchParams.set("session", session);
        }

        const socket = new WebSocket(url);
        socket.binaryType = "arraybuffer";
        socket.onmessage = event => this.#handleMessage(socket, event.data);
        socket.onclose = event => this.#handleClose(event.code);
        this.#socket = socket;
    }

    #handleMessage(socket, data) {
        if (this.#disposed) {
            return;
        }

        if (typeof data === "string") {
            // A new connection: the next message is the output so far.
            sessionStorage.setItem(sessionKey, JSON.parse(data).session);
            this.#reconnectDelay = 0;
            this.#replaying = true;
            this.#shown = 0;
            this.#terminal.reset();
            // The size may have changed while connecting.
            this.#send(JSON.stringify({ columns: this.#terminal.cols, rows: this.#terminal.rows }));
            return;
        }

        this.#terminal.write(new Uint8Array(data), () => {
            if (socket !== this.#socket) {
                return;
            }

            this.#replaying = false;
            this.#shown += data.byteLength;
            if (this.#shown >= acknowledgeEvery) {
                this.#send(JSON.stringify({ acknowledged: this.#shown }));
                this.#shown = 0;
            }
        });
    }

    #handleClose(code) {
        if (this.#disposed) {
            return;
        }

        if (code === ended || code === takenOver) {
            if (code === ended) {
                sessionStorage.removeItem(sessionKey);
            }

            this.#waitsForEnter = true;
            this.#showNotice(code === ended ? this.#strings.ended : this.#strings.takenOver);
            return;
        }

        if (this.#reconnectDelay === 0) {
            this.#showNotice(this.#strings.reconnecting);
        }

        this.#reconnectDelay = Math.min(this.#reconnectDelay + 1000, maxReconnectDelay);
        this.#reconnectTimer = setTimeout(() => this.#connect(), this.#reconnectDelay);
    }

    // Timers are slow in a hidden page, so a phone reconnects as soon as it is unlocked.
    #reconnectWhenVisible = () => {
        if (document.visibilityState === "visible" && this.#reconnectTimer !== undefined) {
            this.#connect();
        }
    };

    #handleInput(data) {
        if (this.#waitsForEnter) {
            if (data === "\r") {
                this.#connect();
            }

            return;
        }

        // The repeated output may contain questions to the terminal, which the shell got answers to the first time.
        if (!this.#replaying) {
            this.#send(this.#encoder.encode(data));
        }
    }

    // Copy and paste as in Windows Terminal: Ctrl+C copies when there is a selection and interrupts otherwise.
    // The browser does the rest, because the clipboard API is not available over HTTP.
    #handleKey(event) {
        if (event.type !== "keydown" || !event.ctrlKey || event.altKey || event.shiftKey) {
            return true;
        }

        if (event.code === "KeyC" && this.#terminal.hasSelection()) {
            setTimeout(() => this.#terminal.clearSelection());
            return false;
        }

        return event.code !== "KeyV";
    }

    #send(data) {
        if (this.#socket?.readyState === WebSocket.OPEN) {
            this.#socket.send(data);
        }
    }

    #showNotice(text) {
        this.#terminal.write(`\r\n\x1b[0;33m${text}\x1b[0m\r\n`);
    }
}
