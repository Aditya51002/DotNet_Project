(() => {
    const MEMORY_SYMBOLS = ['🌟', '🌈', '🌻', '🦋'];
    const WORD_CHALLENGES = [
        { scrambled: 'MLAC', answer: 'CALM', hint: 'Peaceful and relaxed' },
        { scrambled: 'EKSIM', answer: 'SMILE', hint: 'A happy expression' },
        { scrambled: 'AVREB', answer: 'BRAVE', hint: 'Ready to try even when unsure' }
    ];
    const QUIZ_QUESTIONS = [
        {
            q: 'What is a helpful thing to do when you feel stressed?',
            options: ['Take slow deep breaths', 'Keep everything bottled up', 'Skip sleep'],
            correct: 0
        },
        {
            q: 'Who can you talk to if something feels serious or unsafe?',
            options: ['A trusted adult like a parent or teacher', 'Nobody at all', 'A stranger online'],
            correct: 0
        }
    ];

    function normalizeResult(raw) {
        if (!raw) return null;
        return {
            capabilityId: raw.capabilityId || raw.capability || '',
            correlationId: raw.correlationId || raw.correlation_id || '',
            status: raw.status || 'Failed',
            spokenSummary: raw.spokenSummary || raw.spoken_summary || '',
            data: raw.data || {},
            error: raw.error || null
        };
    }

    function el(tag, className, text) {
        const node = document.createElement(tag);
        if (className) node.className = className;
        if (text !== undefined && text !== null) node.textContent = text;
        return node;
    }

    async function executeCapabilityRequest(payload, getCsrfToken) {
        const token = typeof getCsrfToken === 'function' ? getCsrfToken() : '';
        const res = await fetch('/api/capabilities/execute', {
            method: 'POST',
            headers: {
                'Content-Type': 'application/json',
                'RequestVerificationToken': token,
                'X-CSRF-TOKEN': token
            },
            body: JSON.stringify(payload)
        });
        const body = await res.json().catch(() => null);
        return { ok: res.ok, status: res.status, body };
    }

    function renderBreathingCard(card, result, options) {
        const style = (result.data?.style || 'Gentle').toString();
        const durationMinutes = Number(result.data?.durationMinutes || 3);
        const totalSeconds = Math.max(15, Math.min(900, durationMinutes * 60));
        const phases = style === 'Box'
            ? [
                { label: 'Inhale', seconds: 4, css: 'phase-inhale' },
                { label: 'Hold', seconds: 4, css: 'phase-hold' },
                { label: 'Exhale', seconds: 4, css: 'phase-exhale' },
                { label: 'Rest', seconds: 4, css: 'phase-rest' }
            ]
            : [
                { label: 'Inhale', seconds: 4, css: 'phase-inhale' },
                { label: 'Exhale', seconds: 6, css: 'phase-exhale' }
            ];

        const header = el('div', 'capability-card-header');
        header.appendChild(el('h3', 'capability-card-title', `${style} Breathing Exercise`));
        header.appendChild(el('span', 'badge bg-primary-subtle text-primary', `${durationMinutes} min`));
        card.appendChild(header);

        const stage = el('div', 'capability-breathing-stage');
        const circle = el('div', 'capability-breathing-circle');
        const phaseLabel = el('span', '', 'Ready');
        const countdownEl = el('span', 'fs-4', String(phases[0].seconds));
        circle.appendChild(phaseLabel);
        circle.appendChild(countdownEl);

        const remainingEl = el('div', 'small text-muted', `${durationMinutes}:00 remaining`);
        const statusEl = el('div', 'small text-muted', 'Press Start whenever you are ready. You can pause or stop anytime.');

        const controls = el('div', 'd-flex flex-wrap gap-2 justify-content-center');
        const startBtn = el('button', 'btn btn-sm btn-primary', 'Start');
        const pauseBtn = el('button', 'btn btn-sm btn-outline-secondary', 'Pause');
        const endBtn = el('button', 'btn btn-sm btn-outline-danger', 'End Early');
        startBtn.type = 'button';
        pauseBtn.type = 'button';
        endBtn.type = 'button';
        pauseBtn.disabled = true;
        endBtn.disabled = true;

        controls.appendChild(startBtn);
        controls.appendChild(pauseBtn);
        controls.appendChild(endBtn);
        stage.appendChild(circle);
        stage.appendChild(remainingEl);
        stage.appendChild(statusEl);
        stage.appendChild(controls);
        card.appendChild(stage);

        let timer = null;
        let paused = false;
        let elapsed = 0;
        let phaseIdx = 0;
        let phaseLeft = phases[0].seconds;

        const stopTimer = () => {
            if (timer !== null) {
                clearInterval(timer);
                timer = null;
            }
        };

        const renderTick = () => {
            const p = phases[phaseIdx % phases.length];
            circle.className = `capability-breathing-circle ${p.css}`;
            phaseLabel.textContent = p.label;
            countdownEl.textContent = String(phaseLeft);
            const rem = Math.max(0, totalSeconds - elapsed);
            const mins = Math.floor(rem / 60);
            const secs = rem % 60;
            remainingEl.textContent = `${mins}:${secs.toString().padStart(2, '0')} remaining`;
        };

        const completeExercise = async () => {
            stopTimer();
            circle.className = 'capability-breathing-circle';
            phaseLabel.textContent = 'Done';
            countdownEl.textContent = '0';
            remainingEl.textContent = '0:00 remaining';
            statusEl.textContent = 'Nice work taking a calm breathing break!';
            startBtn.disabled = false;
            startBtn.textContent = 'Do Again';
            pauseBtn.disabled = true;
            endBtn.disabled = true;
            try {
                const token = typeof options.getCsrfToken === 'function' ? options.getCsrfToken() : '';
                await fetch('/api/relaxation/complete', {
                    method: 'POST',
                    headers: {
                        'Content-Type': 'application/json',
                        'RequestVerificationToken': token,
                        'X-CSRF-TOKEN': token
                    },
                    body: JSON.stringify({ exerciseType: 'Breathing', durationSeconds: totalSeconds, wasCompleted: true })
                });
            } catch {
                // optional tracking
            }
        };

        startBtn.addEventListener('click', () => {
            stopTimer();
            paused = false;
            elapsed = 0;
            phaseIdx = 0;
            phaseLeft = phases[0].seconds;
            startBtn.disabled = true;
            pauseBtn.disabled = false;
            pauseBtn.textContent = 'Pause';
            endBtn.disabled = false;
            statusEl.textContent = 'Follow the circle gently at your own pace.';
            renderTick();

            timer = setInterval(() => {
                if (paused) return;
                elapsed += 1;
                phaseLeft -= 1;
                if (elapsed >= totalSeconds) {
                    completeExercise();
                    return;
                }
                if (phaseLeft <= 0) {
                    phaseIdx = (phaseIdx + 1) % phases.length;
                    phaseLeft = phases[phaseIdx].seconds;
                }
                renderTick();
            }, 1000);
        });

        pauseBtn.addEventListener('click', () => {
            paused = !paused;
            pauseBtn.textContent = paused ? 'Resume' : 'Pause';
            statusEl.textContent = paused ? 'Paused. Resume whenever you feel ready.' : 'Follow the circle gently at your own pace.';
        });

        endBtn.addEventListener('click', () => {
            stopTimer();
            circle.className = 'capability-breathing-circle';
            phaseLabel.textContent = 'Stopped';
            countdownEl.textContent = '--';
            statusEl.textContent = 'Exercise ended early — that is completely okay.';
            startBtn.disabled = false;
            startBtn.textContent = 'Start';
            pauseBtn.disabled = true;
            endBtn.disabled = true;
        });
    }

    function renderGameCard(card, result) {
        const gameType = (result.data?.gameType || 'Grounding').toString();
        const prompts = Array.isArray(result.data?.prompts) ? result.data.prompts : [];

        const header = el('div', 'capability-card-header');
        header.appendChild(el('h3', 'capability-card-title', 'Calm Activity & Mini-Games'));
        header.appendChild(el('span', 'badge bg-success-subtle text-success', gameType));
        card.appendChild(header);

        const tabs = el('div', 'btn-group btn-group-sm mb-2');
        const body = el('div', '');
        card.appendChild(tabs);
        card.appendChild(body);

        const tabDefs = [
            { id: 'guided', label: gameType },
            { id: 'memory', label: 'Memory Match' },
            { id: 'word', label: 'Word Challenge' },
            { id: 'quiz', label: 'Quick Quiz' }
        ];

        const renderGuided = () => {
            body.innerHTML = '';
            const list = el('ul', 'list-group list-group-flush small');
            const items = prompts.length > 0
                ? prompts
                : ['Name 5 things you can see.', 'Notice 4 things you can feel.', 'Listen for 3 sounds.'];
            items.forEach(p => {
                const li = el('li', 'list-group-item px-0');
                const label = el('label', 'd-flex align-items-center gap-2 mb-0');
                const cb = document.createElement('input');
                cb.type = 'checkbox';
                cb.className = 'form-check-input mt-0';
                label.appendChild(cb);
                label.appendChild(el('span', '', p));
                li.appendChild(label);
                list.appendChild(li);
            });
            body.appendChild(list);
        };

        const renderMemory = () => {
            body.innerHTML = '';
            const deck = [...MEMORY_SYMBOLS, ...MEMORY_SYMBOLS].sort(() => Math.random() - 0.5);
            let flipped = [];
            let matchedCount = 0;
            let moves = 0;
            let seconds = 0;
            const info = el('div', 'small text-muted mb-1', 'Moves: 0 · Time: 0s');
            const grid = el('div', 'capability-memory-grid');
            const timer = setInterval(() => {
                if (!document.body.contains(grid)) {
                    clearInterval(timer);
                    return;
                }
                if (matchedCount < deck.length) {
                    seconds += 1;
                    info.textContent = `Moves: ${moves} · Time: ${seconds}s`;
                }
            }, 1000);

            deck.forEach((sym, idx) => {
                const tile = el('button', 'capability-memory-tile', '?');
                tile.type = 'button';
                tile.setAttribute('aria-label', `Memory card ${idx + 1}`);
                tile.addEventListener('click', () => {
                    if (tile.classList.contains('matched') || tile.classList.contains('flipped') || flipped.length >= 2) return;
                    tile.classList.add('flipped');
                    tile.textContent = sym;
                    flipped.push({ tile, sym });
                    if (flipped.length === 2) {
                        moves += 1;
                        info.textContent = `Moves: ${moves} · Time: ${seconds}s`;
                        const [a, b] = flipped;
                        if (a.sym === b.sym) {
                            a.tile.classList.add('matched');
                            b.tile.classList.add('matched');
                            matchedCount += 2;
                            flipped = [];
                            if (matchedCount === deck.length) {
                                clearInterval(timer);
                                info.textContent = `All pairs matched in ${moves} moves (${seconds}s)!`;
                            }
                        } else {
                            setTimeout(() => {
                                a.tile.classList.remove('flipped');
                                b.tile.classList.remove('flipped');
                                a.tile.textContent = '?';
                                b.tile.textContent = '?';
                                flipped = [];
                            }, 650);
                        }
                    }
                });
                grid.appendChild(tile);
            });
            body.appendChild(info);
            body.appendChild(grid);
        };

        const renderWord = () => {
            body.innerHTML = '';
            let idx = 0;
            let score = 0;
            const promptEl = el('div', 'fw-semibold mb-1');
            const hintEl = el('div', 'small text-muted mb-2');
            const input = document.createElement('input');
            input.type = 'text';
            input.className = 'form-control form-control-sm mb-2';
            input.placeholder = 'Type your word...';
            const feedbackEl = el('div', 'small mb-2');
            const submitBtn = el('button', 'btn btn-sm btn-primary', 'Check Answer');
            submitBtn.type = 'button';

            const showCurrent = () => {
                const item = WORD_CHALLENGES[idx];
                promptEl.textContent = `Unscramble: ${item.scrambled} (Score: ${score})`;
                hintEl.textContent = `Hint: ${item.hint}`;
                input.value = '';
            };

            submitBtn.addEventListener('click', () => {
                const item = WORD_CHALLENGES[idx];
                if (input.value.trim().toUpperCase() === item.answer) {
                    score += 1;
                    feedbackEl.className = 'small text-success mb-2';
                    feedbackEl.textContent = `Nice! "${item.answer}" is right.`;
                    idx = (idx + 1) % WORD_CHALLENGES.length;
                    showCurrent();
                } else {
                    feedbackEl.className = 'small text-muted mb-2';
                    feedbackEl.textContent = 'Good try! Use the hint and try again.';
                }
            });

            showCurrent();
            body.appendChild(promptEl);
            body.appendChild(hintEl);
            body.appendChild(input);
            body.appendChild(feedbackEl);
            body.appendChild(submitBtn);
        };

        const renderQuiz = () => {
            body.innerHTML = '';
            let qIdx = 0;
            let score = 0;

            const renderQ = () => {
                body.innerHTML = '';
                if (qIdx >= QUIZ_QUESTIONS.length) {
                    body.appendChild(el('div', 'fw-semibold text-success', `Quiz complete! Score: ${score} / ${QUIZ_QUESTIONS.length}`));
                    return;
                }
                const q = QUIZ_QUESTIONS[qIdx];
                body.appendChild(el('div', 'fw-semibold small mb-2', q.q));
                const feedback = el('div', 'small mt-2');
                q.options.forEach((opt, i) => {
                    const btn = el('button', 'btn btn-sm btn-outline-primary d-block w-100 text-start mb-1', opt);
                    btn.type = 'button';
                    btn.addEventListener('click', () => {
                        if (i === q.correct) {
                            score += 1;
                            feedback.className = 'small text-success mt-2';
                            feedback.textContent = 'Great answer!';
                        } else {
                            feedback.className = 'small text-muted mt-2';
                            feedback.textContent = `Helpful reminder: ${q.options[q.correct]}`;
                        }
                        setTimeout(() => {
                            qIdx += 1;
                            renderQ();
                        }, 800);
                    });
                    body.appendChild(btn);
                });
                body.appendChild(feedback);
            };
            renderQ();
        };

        const handlers = { guided: renderGuided, memory: renderMemory, word: renderWord, quiz: renderQuiz };
        tabDefs.forEach((t, index) => {
            const btn = el('button', `btn ${index === 0 ? 'btn-primary' : 'btn-outline-primary'}`, t.label);
            btn.type = 'button';
            btn.addEventListener('click', () => {
                Array.from(tabs.children).forEach(b => b.className = 'btn btn-outline-primary');
                btn.className = 'btn btn-primary';
                handlers[t.id]();
            });
            tabs.appendChild(btn);
        });
        renderGuided();
    }

    function renderJournalDraftCard(card, result, options) {
        const prompts = result.data?.prompts || {};
        const header = el('div', 'capability-card-header');
        header.appendChild(el('h3', 'capability-card-title', 'Private Journal Draft'));
        header.appendChild(el('span', 'badge bg-warning-subtle text-dark', 'Not saved yet'));
        card.appendChild(header);

        const bestInput = document.createElement('textarea');
        bestInput.className = 'form-control form-control-sm mb-2';
        bestInput.rows = 2;
        bestInput.placeholder = prompts.bestPart || 'Best part of your day...';

        const diffInput = document.createElement('textarea');
        diffInput.className = 'form-control form-control-sm mb-2';
        diffInput.rows = 2;
        diffInput.placeholder = prompts.difficultPart || 'Anything tricky or hard today...';

        const dayInput = document.createElement('textarea');
        dayInput.className = 'form-control form-control-sm mb-2';
        dayInput.rows = 2;
        dayInput.placeholder = prompts.dayDescription || 'How would you describe your day?';

        const emotionSelect = document.createElement('select');
        emotionSelect.className = 'form-select form-select-sm mb-2';
        ['', 'Calm', 'Happy', 'Tired', 'Worried'].forEach(em => {
            const opt = document.createElement('option');
            opt.value = em;
            opt.textContent = em ? `Feeling: ${em}` : 'Select an emotion (optional)';
            emotionSelect.appendChild(opt);
        });

        const statusEl = el('div', 'small text-muted mb-2', 'Review your draft. Nothing is saved unless you confirm.');
        const actions = el('div', 'd-flex flex-wrap gap-2');
        const saveBtn = el('button', 'btn btn-sm btn-primary', 'Confirm & Save Journal');
        const discardBtn = el('button', 'btn btn-sm btn-outline-secondary', 'Discard Draft');
        saveBtn.type = 'button';
        discardBtn.type = 'button';

        actions.appendChild(saveBtn);
        actions.appendChild(discardBtn);
        card.appendChild(bestInput);
        card.appendChild(diffInput);
        card.appendChild(dayInput);
        card.appendChild(emotionSelect);
        card.appendChild(statusEl);
        card.appendChild(actions);

        discardBtn.addEventListener('click', () => {
            card.innerHTML = '';
            card.appendChild(el('div', 'small text-muted', 'Journal draft discarded. Nothing was saved.'));
        });

        saveBtn.addEventListener('click', async () => {
            if (saveBtn.disabled) return;
            const bestPart = bestInput.value.trim();
            const difficultPart = diffInput.value.trim();
            const dayDescription = dayInput.value.trim();
            if (!bestPart || !difficultPart || !dayDescription) {
                statusEl.className = 'small text-danger mb-2';
                statusEl.textContent = 'Please fill in the three reflection boxes before saving.';
                return;
            }

            saveBtn.disabled = true;
            discardBtn.disabled = true;
            statusEl.className = 'small text-muted mb-2';
            statusEl.textContent = 'Saving your private journal...';

            try {
                const resp = await executeCapabilityRequest({
                    capabilityId: 'journal.submit',
                    sessionId: options.sessionId || '',
                    correlationId: result.correlationId || undefined,
                    confirmedByUser: true,
                    parameters: {
                        bestPart,
                        difficultPart,
                        dayDescription,
                        emotion: emotionSelect.value || undefined
                    }
                }, options.getCsrfToken);

                if (resp.ok && resp.body?.status === 'Completed') {
                    card.innerHTML = '';
                    card.appendChild(el('div', 'small text-success fw-semibold', resp.body.spokenSummary || 'Your private journal entry for today has been saved.'));
                } else {
                    statusEl.className = 'small text-danger mb-2';
                    statusEl.textContent = resp.body?.spokenSummary || 'Could not save your journal entry right now.';
                    saveBtn.disabled = false;
                    discardBtn.disabled = false;
                }
            } catch {
                statusEl.className = 'small text-danger mb-2';
                statusEl.textContent = 'Connection issue while saving. Your draft is still here.';
                saveBtn.disabled = false;
                discardBtn.disabled = false;
            }
        });
    }

    function renderMoodCard(card, result, options) {
        const header = el('div', 'capability-card-header');
        header.appendChild(el('h3', 'capability-card-title', 'Mood Check-In'));
        card.appendChild(header);

        if (result.status === 'Completed' || result.status === 'completed') {
            const mood = result.data?.mood || '';
            card.appendChild(el('div', 'small text-success fw-semibold', mood ? `Recorded mood: ${mood}` : (result.spokenSummary || 'Mood recorded.')));
            return;
        }

        const prompt = el('div', 'small text-muted mb-2', 'Choose how you are feeling right now:');
        const row = el('div', 'd-flex flex-wrap gap-2');
        const statusEl = el('div', 'small mt-2');
        ['Great', 'Good', 'Okay', 'Low', 'Worried'].forEach(mood => {
            const btn = el('button', 'btn btn-sm btn-outline-primary', mood);
            btn.type = 'button';
            btn.addEventListener('click', async () => {
                Array.from(row.children).forEach(b => b.disabled = true);
                statusEl.textContent = 'Saving mood...';
                try {
                    const resp = await executeCapabilityRequest({
                        capabilityId: 'mood.record',
                        sessionId: options.sessionId || '',
                        parameters: { mood }
                    }, options.getCsrfToken);
                    if (resp.ok && resp.body?.status === 'Completed') {
                        card.innerHTML = '';
                        card.appendChild(el('div', 'small text-success fw-semibold', resp.body.spokenSummary || `Recorded mood: ${mood}`));
                    } else {
                        statusEl.textContent = resp.body?.spokenSummary || 'Could not record mood right now.';
                        Array.from(row.children).forEach(b => b.disabled = false);
                    }
                } catch {
                    statusEl.textContent = 'Connection issue. Please try again.';
                    Array.from(row.children).forEach(b => b.disabled = false);
                }
            });
            row.appendChild(btn);
        });
        card.appendChild(prompt);
        card.appendChild(row);
        card.appendChild(statusEl);
    }

    window.MindCareChildCapabilities = {
        render(container, rawResult, options = {}) {
            const result = normalizeResult(rawResult);
            if (!container || !result || !result.capabilityId) return;

            const card = el('div', 'capability-card');
            const id = result.capabilityId;

            if (id === 'breathing.start' || id === 'start_relaxation_exercise') {
                renderBreathingCard(card, result, options);
            } else if (id === 'game.start') {
                renderGameCard(card, result);
            } else if (id === 'journal.draft' || id === 'journal.submit') {
                renderJournalDraftCard(card, result, options);
            } else if (id === 'mood.record' || id === 'log_mood_checkin') {
                renderMoodCard(card, result, options);
            } else {
                return;
            }

            container.appendChild(card);
            container.scrollTop = container.scrollHeight;
        }
    };
})();
