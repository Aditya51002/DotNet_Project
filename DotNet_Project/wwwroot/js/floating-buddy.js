document.addEventListener('DOMContentLoaded', () => {
    const trigger = document.getElementById('floatingBuddyTrigger');
    const panel = document.getElementById('floatingBuddyPanel');
    const closeBtn = document.getElementById('floatingBuddyClose');
    if (!trigger || !panel) return;

    const form = document.getElementById('floatingBuddyForm');
    const input = document.getElementById('floatingBuddyInput');
    const messages = document.getElementById('floatingBuddyMessages');
    const typing = document.getElementById('floatingBuddyTyping');

    const chatModeBtn = document.getElementById('floatingModeChatBtn');
    const voiceModeBtn = document.getElementById('floatingModeVoiceBtn');
    const chatView = document.getElementById('floatingBuddyChatView');
    const voiceView = document.getElementById('floatingBuddyVoiceView');

    const voiceStartBtn = document.getElementById('floatingVoiceStartBtn');
    const voiceMuteBtn = document.getElementById('floatingVoiceMuteBtn');
    const voiceEndBtn = document.getElementById('floatingVoiceEndBtn');
    const voiceLangSelect = document.getElementById('floatingVoiceLangSelect');
    const voiceStateBadge = document.getElementById('floatingVoiceStateBadge');
    const voiceStateText = document.getElementById('floatingVoiceStateText');
    const voiceError = document.getElementById('floatingVoiceError');
    const voiceTranscript = document.getElementById('floatingVoiceTranscript');
    const voiceAudioHost = document.getElementById('floatingVoiceAudioHost');

    const conversationsEndpoint = panel.dataset.conversationsEndpoint || '/api/chat/conversations';
    const historyEndpoint = panel.dataset.historyEndpoint || '/api/chat/history';
    const idKey = panel.dataset.storageKey || 'mindcare-buddy-conversation-id';
    const modeKey = panel.dataset.modeStorageKey || 'mindcare-buddy-mode';
    const userSenderKey = panel.dataset.userSender || 'child';
    const convPrefix = panel.dataset.convPrefix || 'conv';
    const voiceMode = panel.dataset.voiceMode || 'ChildBuddy';

    let historyLoaded = false;
    let activeMode = sessionStorage.getItem(modeKey) === 'voice' ? 'voice' : 'chat';

    const STATES = {
        Idle: 'Idle',
        RequestingPermission: 'RequestingPermission',
        Connecting: 'Connecting',
        Listening: 'Listening',
        Processing: 'Processing',
        Speaking: 'Speaking',
        Reconnecting: 'Reconnecting',
        Disconnected: 'Disconnected',
        Error: 'Error'
    };

    const STATE_LABELS = {
        Idle: 'Idle — Ready to start',
        RequestingPermission: 'Requesting microphone permission...',
        Connecting: 'Connecting...',
        Listening: 'Listening (mic active)',
        Processing: 'Thinking...',
        Speaking: 'Speaking...',
        Reconnecting: 'Reconnecting...',
        Disconnected: 'Disconnected',
        Error: 'Voice unavailable'
    };

    let voiceState = STATES.Idle;
    let activeVoiceSession = null;
    let room = null;
    let micStream = null;
    let isMuted = false;
    let sessionEndedNotified = false;
    const seenSegments = new Set();

    const getCsrfToken = () => document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';

    const getConversationId = async () => {
        let id = sessionStorage.getItem(idKey);
        if (!id) {
            try {
                const res = await fetch(conversationsEndpoint);
                if (res.ok) {
                    const list = await res.json();
                    if (Array.isArray(list) && list.length > 0) {
                        id = list[0].conversationId;
                    }
                }
            } catch {
                // fallback
            }
        }
        if (!id) {
            id = crypto.randomUUID ? `${convPrefix}-${crypto.randomUUID()}` : `${convPrefix}-${Date.now()}`;
        }
        sessionStorage.setItem(idKey, id);
        return id;
    };

    const appendMessage = (text, sender) => {
        if (!messages) return;
        const div = document.createElement('div');
        div.className = `floating-msg floating-msg-${sender}`;
        div.textContent = text;
        messages.appendChild(div);
        messages.scrollTop = messages.scrollHeight;
    };

    const loadHistoryOnce = async () => {
        if (historyLoaded || !messages) return;
        historyLoaded = true;
        try {
            const convId = await getConversationId();
            const res = await fetch(`${historyEndpoint}/${encodeURIComponent(convId)}`);
            if (res.ok) {
                const data = await res.json();
                if (data.messages && data.messages.length > 0) {
                    messages.innerHTML = '';
                    data.messages.forEach(m => {
                        appendMessage(m.message, m.sender === userSenderKey ? 'user' : 'bot');
                    });
                }
            }
        } catch {
            // Keep default greeting
        }
    };

    const isVoiceActive = () => [
        STATES.RequestingPermission,
        STATES.Connecting,
        STATES.Listening,
        STATES.Processing,
        STATES.Speaking,
        STATES.Reconnecting
    ].includes(voiceState);

    const setVoiceState = (next, customText) => {
        voiceState = next;
        if (voiceStateText) voiceStateText.textContent = customText || STATE_LABELS[next] || next;
        if (voiceStateBadge) {
            voiceStateBadge.className = 'badge ' + (
                next === STATES.Error ? 'bg-danger-subtle text-danger border border-danger-subtle' :
                next === STATES.Listening && !isMuted ? 'bg-success-subtle text-success border border-success-subtle' :
                next === STATES.Speaking ? 'bg-primary-subtle text-primary border border-primary-subtle' :
                'bg-light text-dark border'
            );
        }
        const active = [STATES.Connecting, STATES.Listening, STATES.Processing, STATES.Speaking, STATES.Reconnecting].includes(next);
        if (voiceStartBtn) voiceStartBtn.disabled = active || next === STATES.RequestingPermission;
        if (voiceMuteBtn) voiceMuteBtn.disabled = !active;
        if (voiceEndBtn) voiceEndBtn.disabled = !active;
        if (voiceLangSelect) voiceLangSelect.disabled = active || next === STATES.RequestingPermission;
    };

    const showVoiceError = (msg) => {
        if (!voiceError) return;
        voiceError.textContent = msg;
        voiceError.classList.remove('d-none');
    };

    const clearVoiceError = () => {
        if (!voiceError) return;
        voiceError.textContent = '';
        voiceError.classList.add('d-none');
    };

    const appendVoiceTranscript = (sender, text, id) => {
        if (!voiceTranscript || !text) return;
        if (id && seenSegments.has(id)) return;
        if (id) seenSegments.add(id);

        voiceTranscript.querySelector('[data-empty-hint]')?.remove();
        const div = document.createElement('div');
        div.className = `floating-msg floating-msg-${sender === 'user' ? 'user' : 'bot'}`;
        div.textContent = text;
        voiceTranscript.appendChild(div);
        voiceTranscript.scrollTop = voiceTranscript.scrollHeight;
    };

    const stopVoiceMedia = () => {
        if (micStream) {
            micStream.getTracks().forEach(t => t.stop());
            micStream = null;
        }
        if (voiceAudioHost) voiceAudioHost.innerHTML = '';
    };

    const notifyVoiceEnd = async (status = 'Completed', useKeepalive = false) => {
        if (!activeVoiceSession || sessionEndedNotified) return;
        sessionEndedNotified = true;
        const token = getCsrfToken();
        try {
            await fetch('/api/voice/end-session', {
                method: 'POST',
                keepalive: useKeepalive,
                headers: {
                    'Content-Type': 'application/json',
                    'RequestVerificationToken': token,
                    'X-CSRF-TOKEN': token
                },
                body: JSON.stringify({ sessionId: activeVoiceSession.sessionId, status })
            });
        } catch {
            // ignore network errors during teardown
        }
    };

    const endVoiceSession = async (status = 'Completed') => {
        if (room) {
            try { await room.disconnect(); } catch {}
            room = null;
        }
        stopVoiceMedia();
        await notifyVoiceEnd(status, false);
        activeVoiceSession = null;
        setVoiceState(STATES.Disconnected);
    };

    const ensureLiveKitSdk = () => {
        if (typeof window.LivekitClient !== 'undefined') return Promise.resolve();
        return new Promise((resolve, reject) => {
            const existing = document.querySelector('script[data-livekit-sdk]');
            if (existing) {
                existing.addEventListener('load', resolve, { once: true });
                existing.addEventListener('error', () => reject(new Error('Voice SDK failed to load.')), { once: true });
                return;
            }
            const script = document.createElement('script');
            script.src = 'https://cdn.jsdelivr.net/npm/livekit-client@2.11.4/dist/livekit-client.umd.min.js';
            script.dataset.livekitSdk = 'true';
            script.onload = resolve;
            script.onerror = () => reject(new Error('Voice streaming SDK could not be loaded.'));
            document.head.appendChild(script);
        });
    };

    const switchMode = async (mode) => {
        if (mode !== 'chat' && mode !== 'voice') return;
        if (mode === 'chat' && isVoiceActive()) {
            await endVoiceSession('Completed');
            historyLoaded = false;
        }
        activeMode = mode;
        sessionStorage.setItem(modeKey, mode);

        chatModeBtn?.classList.toggle('active', mode === 'chat');
        voiceModeBtn?.classList.toggle('active', mode === 'voice');
        chatModeBtn?.setAttribute('aria-selected', mode === 'chat' ? 'true' : 'false');
        voiceModeBtn?.setAttribute('aria-selected', mode === 'voice' ? 'true' : 'false');

        chatView?.classList.toggle('d-none', mode !== 'chat');
        voiceView?.classList.toggle('d-none', mode !== 'voice');

        if (mode === 'chat') {
            await loadHistoryOnce();
            input?.focus();
        }
    };

    const togglePanel = (open) => {
        const shouldOpen = typeof open === 'boolean' ? open : panel.classList.contains('d-none');
        panel.classList.toggle('d-none', !shouldOpen);
        document.body.classList.toggle('floating-buddy-open', shouldOpen);
        trigger.classList.toggle('d-none', shouldOpen);
        trigger.setAttribute('aria-expanded', shouldOpen ? 'true' : 'false');
        if (shouldOpen) {
            switchMode(activeMode);
        } else {
            trigger.focus();
        }
    };

    trigger.addEventListener('click', () => togglePanel());
    closeBtn?.addEventListener('click', () => togglePanel(false));
    chatModeBtn?.addEventListener('click', () => switchMode('chat'));
    voiceModeBtn?.addEventListener('click', () => switchMode('voice'));

    panel.addEventListener('keydown', (e) => {
        if (e.key === 'Escape') {
            e.preventDefault();
            togglePanel(false);
        }
    });

    voiceStartBtn?.addEventListener('click', async () => {
        clearVoiceError();
        if (!navigator.mediaDevices?.getUserMedia) {
            setVoiceState(STATES.Error);
            showVoiceError('Microphone access is not supported in this browser. You can use Chat mode instead.');
            return;
        }

        setVoiceState(STATES.RequestingPermission);
        try {
            micStream = await navigator.mediaDevices.getUserMedia({ audio: true });
        } catch (err) {
            setVoiceState(STATES.Error, 'Microphone permission needed');
            showVoiceError(err?.name === 'NotFoundError'
                ? 'No microphone detected. Please connect a microphone or switch to Chat.'
                : 'Microphone permission was denied. Allow microphone access or switch to Chat.');
            return;
        }

        setVoiceState(STATES.Connecting);
        sessionEndedNotified = false;

        try {
            await ensureLiveKitSdk();
            const convId = await getConversationId();
            const token = getCsrfToken();

            const res = await fetch('/api/voice/session', {
                method: 'POST',
                headers: {
                    'Content-Type': 'application/json',
                    'RequestVerificationToken': token,
                    'X-CSRF-TOKEN': token
                },
                body: JSON.stringify({
                    voiceMode,
                    preferredLanguage: voiceLangSelect?.value || 'English',
                    conversationId: convId
                })
            });

            if (!res.ok) {
                const errJson = await res.json().catch(() => null);
                const errText = errJson?.errors ? Object.values(errJson.errors).flat().join(' ') : 'Could not start voice session.';
                throw new Error(errText);
            }

            activeVoiceSession = await res.json();
            if (activeVoiceSession.conversationId) {
                sessionStorage.setItem(idKey, activeVoiceSession.conversationId);
            }

            const { Room, RoomEvent } = window.LivekitClient;
            room = new Room({ adaptiveStream: true, dynacast: true });

            room.on(RoomEvent.TrackSubscribed, (track) => {
                if (track.kind === 'audio' && voiceAudioHost) {
                    const el = track.attach();
                    el.autoplay = true;
                    voiceAudioHost.appendChild(el);
                    setVoiceState(STATES.Speaking);
                }
            });

            room.on(RoomEvent.Reconnecting, () => setVoiceState(STATES.Reconnecting));
            room.on(RoomEvent.Reconnected, () => setVoiceState(STATES.Listening, isMuted ? 'Listening (muted)' : undefined));
            room.on(RoomEvent.Disconnected, () => {
                stopVoiceMedia();
                notifyVoiceEnd('Interrupted', false);
                activeVoiceSession = null;
                setVoiceState(STATES.Disconnected);
            });

            room.on(RoomEvent.TranscriptionReceived, (segments, participant) => {
                const isLocal = participant?.identity === room?.localParticipant?.identity;
                for (const seg of segments) {
                    if (seg.final && seg.text) {
                        appendVoiceTranscript(isLocal ? 'user' : 'assistant', seg.text, seg.id);
                        setVoiceState(isLocal ? STATES.Processing : STATES.Listening);
                    }
                }
            });

            await room.connect(activeVoiceSession.liveKitUrl, activeVoiceSession.token);
            await room.localParticipant.setMicrophoneEnabled(true);
            isMuted = false;
            setVoiceState(STATES.Listening);
        } catch (err) {
            stopVoiceMedia();
            await notifyVoiceEnd('Failed', false);
            activeVoiceSession = null;
            setVoiceState(STATES.Error);
            showVoiceError(err?.message || 'Unable to connect to Voice Buddy. You can switch to Chat.');
        }
    });

    voiceMuteBtn?.addEventListener('click', async () => {
        if (!room) return;
        isMuted = !isMuted;
        try {
            await room.localParticipant.setMicrophoneEnabled(!isMuted);
            voiceMuteBtn.innerHTML = isMuted
                ? '<i class="bi bi-mic-mute-fill" aria-hidden="true"></i>'
                : '<i class="bi bi-mic-fill" aria-hidden="true"></i>';
            setVoiceState(voiceState, isMuted ? 'Listening (muted)' : undefined);
        } catch {
            showVoiceError('Could not toggle microphone.');
        }
    });

    voiceEndBtn?.addEventListener('click', () => endVoiceSession('Completed'));

    window.addEventListener('beforeunload', () => {
        stopVoiceMedia();
        notifyVoiceEnd('Interrupted', true);
    });

    if (form && input && messages) {
        let isSending = false;

        const send = async () => {
            const text = input.value.trim();
            if (!text || isSending) return;
            isSending = true;

            appendMessage(text, 'user');
            input.value = '';
            input.style.height = 'auto';
            typing?.classList.remove('d-none');

            const token = getCsrfToken();
            try {
                const convId = await getConversationId();
                const endpoint = form.dataset.endpoint || '/Chat/SendMessage';
                const res = await fetch(endpoint, {
                    method: 'POST',
                    headers: {
                        'Content-Type': 'application/json',
                        'RequestVerificationToken': token,
                        'X-CSRF-TOKEN': token
                    },
                    body: JSON.stringify({ message: text, conversationId: convId })
                });

                if (res.ok) {
                    const data = await res.json();
                    if (data.conversationId) sessionStorage.setItem(idKey, data.conversationId);
                    if (data.buddyReply?.message) {
                        appendMessage(data.buddyReply.message, 'bot');
                    }
                } else {
                    appendMessage("I'm here with you. Please try sending your message again.", 'bot');
                }
            } catch {
                appendMessage("I'm here with you. Please check your connection and try again.", 'bot');
            } finally {
                typing?.classList.add('d-none');
                isSending = false;
            }
        };

        form.addEventListener('submit', e => {
            e.preventDefault();
            send();
        });

        input.addEventListener('keydown', e => {
            if (e.key === 'Enter' && !e.shiftKey) {
                e.preventDefault();
                send();
            }
        });
    }
});
