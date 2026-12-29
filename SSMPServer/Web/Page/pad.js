'use strict';

/*
 * A controller, through the browser's Gamepad API. It moves the same focus as the keyboard, so that whatever is
 * selected, explained and pressed is the same. Loaded after app.js, whose functions it uses.
 *
 * A section can handle the controller itself, by an entry in `controllers` (app.js) under the name of its tab:
 *
 *   controllers.map = {
 *       hints: [['pad-stick', 'Move the map'], ['pad-triggers', 'Zoom']],   // or a function; drawings of ink.svg
 *       press(button, repeated) { return true; },     // see BUTTONS, and up, down, left, right; true = done, else
 *                                                     // what it does everywhere happens
 *       frame({ x, y, rx, ry, lt, rt, seconds }) {}   // every picture: sticks -1..1, triggers 0..1, dead zone removed
 *   };
 *
 * The buttons that change the section (lb, rb) always do that, and a question on the screen always comes first.
 */
(() => {
    // Missing or refused, for example without a secure context: simply no controller
    const gamepads = () => {
        try {
            return [...navigator.getGamepads()].filter(g => g?.connected && g.mapping === 'standard');
        } catch {
            return [];
        }
    };

    // By place, not by letter: a is the lower button, b the right, x the left, y the upper one
    const BUTTONS = { 0: 'a', 1: 'b', 2: 'x', 3: 'y', 4: 'lb', 5: 'rb', 12: 'up', 13: 'down', 14: 'left', 15: 'right' };
    const DIRECTIONS = ['up', 'down', 'left', 'right'];
    const DEAD = .2;          // of the sticks, for what moves smoothly
    const ON = .55;           // the stick counts as a direction from here
    const OFF = .4;           // and until here
    const FIRST = 380;        // ms until a held direction repeats
    const NEXT = 110;

    const pads = new Map();   // index -> { free: buttons seen released, direction of the stick }
    let running = false;
    let last = 0;             // time of the last picture
    let before = new Set();   // what was held in it
    let place = null;         // where it was pressed: a new question or section is a new place
    let held = null;          // the direction that repeats: { direction, since, next }
    let goHome = false;       // the section was changed, its list may still be on the way
    let shownHints = '';

    const root = document.documentElement;
    const seen = element => element && element.checkVisibility();
    const active = () => document.activeElement;
    const isText = element => element?.matches('#password, #ask-input');
    const smooth = v => Math.abs(v) < DEAD ? 0 : (v - Math.sign(v) * DEAD) / (1 - DEAD);

    /* Reading */

    // Everything held now counts only after it was let go
    function forget() {
        for (const pad of pads.values()) {
            pad.free.clear();
            pad.stick = null;
        }
        before = new Set();
        held = null;
    }

    function stickDirection(pad, x, y) {
        const [direction, size] = Math.abs(x) > Math.abs(y)
            ? [x > 0 ? 'right' : 'left', Math.abs(x)] : [y > 0 ? 'down' : 'up', Math.abs(y)];
        // On the way back or slightly to the side it stays what it was
        if (pad.stick) {
            const along = { right: x, left: -x, down: y, up: -y }[pad.stick];
            if (along > OFF && along > size * .7) return pad.stick;
        }
        return size > ON ? direction : null;
    }

    // All controllers together, so that one the browser lists twice does not press twice
    function read() {
        const down = new Set();
        const analog = { x: 0, y: 0, rx: 0, ry: 0, lt: 0, rt: 0 };
        const present = new Set();
        for (const gamepad of gamepads()) {
            present.add(gamepad.index);
            let pad = pads.get(gamepad.index);
            if (!pad) pads.set(gamepad.index, pad = { free: new Set(), stick: null });

            gamepad.buttons.forEach((button, index) => {
                const pressed = button.pressed || button.value > .5;
                if (!pressed) pad.free.add(index);
                else if (pad.free.has(index) && BUTTONS[index]) down.add(BUTTONS[index]);
            });
            const [x = 0, y = 0, rx = 0, ry = 0] = gamepad.axes;
            pad.stick = stickDirection(pad, x, y);
            if (!pad.stick) pad.free.add('stick');
            else if (pad.free.has('stick')) down.add('stick ' + pad.stick);

            const add = (name, value) => {
                if (Math.abs(value) > Math.abs(analog[name])) analog[name] = value;
            };
            add('x', smooth(x));
            add('y', smooth(y));
            add('rx', smooth(rx));
            add('ry', smooth(ry));
            for (const [name, index] of [['lt', 6], ['rt', 7]]) {
                if (pad.free.has(index)) add(name, gamepad.buttons[index]?.value ?? 0);
            }
        }
        for (const index of pads.keys()) if (!present.has(index)) pads.delete(index);
        return { down, analog, present: present.size > 0 };
    }

    function picture(now) {
        if (!running) return;
        requestAnimationFrame(picture);
        const seconds = Math.min(.1, (now - last) / 1000);
        last = now;

        // In the background nothing happens, and what is held on the way back does not count
        if (document.hidden || !document.hasFocus()) return forget();

        // A new question or section: what is still held from before does nothing in it
        const here = $('ask').open ? 'ask' + $('ask-title').textContent : $('app').hidden ? 'login' : tab;
        if (here !== place) {
            if (place === 'login' && usesPad()) goHome = true;
            place = here;
            forget();
        }

        const { down, analog, present } = read();
        if (!present) return stop();

        // The cross goes before the stick; two directions at once are none
        const cross = DIRECTIONS.filter(d => down.has(d));
        const stick = DIRECTIONS.find(d => down.has('stick ' + d));
        const direction = cross.length === 1 ? cross[0] : cross.length ? null : stick ?? null;

        const asking = $('ask').open;
        const own = here === tab ? controllers[tab] : null;
        const moved = Object.values(analog).some(v => v !== 0);
        if (down.size || own && moved) use(true);

        for (const button of down) {
            if (before.has(button) || DIRECTIONS.includes(button) || button.startsWith('stick')) continue;
            press(button, false);
            // A question it opened or closed: the rest belongs to the place before
            if ($('ask').open !== asking) break;
        }
        before = down;

        if (!direction) held = null;
        else if (held?.direction !== direction) {
            held = { direction, since: now, next: now + FIRST };
            press(direction, false);
        } else if (now >= held.next) {
            held.next = now + pause(direction, now - held.since);
            press(direction, true);
        }

        if (own?.frame) own.frame({ ...analog, seconds });
        if (goHome) goHome = !home();
        if (usesPad()) hint();
    }

    // Numbers run faster the longer it is held
    function pause(direction, time) {
        const number = (direction === 'left' || direction === 'right') && active()?.type === 'number';
        return !number ? NEXT : time > 2200 ? 25 : time > 1100 ? 50 : NEXT;
    }

    function start() {
        if (running || !gamepads().length) return;
        running = true;
        last = performance.now();
        requestAnimationFrame(picture);
    }

    function stop() {
        running = false;
        pads.clear();
        forget();
        use(false);
    }

    /* In use: the marks and hints of the controller, no mouse pointer */

    function use(on) {
        if (usesPad() === on) return;
        root.classList.toggle('pad', on);
        if (on) shownHints = '';
        else goHome = false;
    }

    /* Moving the focus */

    function go(element) {
        if (!seen(element) || element.disabled) return false;
        element.focus();
        element.scrollIntoView({ block: 'nearest' });
        return active() === element;
    }

    const panel = () => $('panel-' + tab);
    const lists = () => ({ players: playerLists, world: worldLists })[tab];
    const group = () => groups.get(selected?.setting.group);
    const menu = () => [...$('group-menu').children, $('reset-all'), $('logout')];

    // Where a section begins
    function home() {
        if (tab === 'settings') return go(group()?.choose);
        if (tab === 'characters') return go($('character-menu').querySelector('[aria-current="true"]'));
        if (tab === 'match') return go(matchFields()[0]) || go($('tab-match'));
        const list = lists();
        return go(list ? list.items.get(list.key)?.element : $('tab-' + tab));
    }

    // From one to the next in a row of elements
    function along(elements, step) {
        const all = elements.filter(e => seen(e) && !e.disabled);
        return go(all[all.indexOf(active()) + step]);
    }

    // The next one in this direction as it stands on the screen
    function beside(elements, direction) {
        const box = element => element.getBoundingClientRect();
        const from = box(active());
        const [dx, dy] = { left: [-1, 0], right: [1, 0], up: [0, -1], down: [0, 1] }[direction];
        let best = null, least = Infinity;
        for (const element of elements) {
            if (element === active() || !seen(element)) continue;
            const to = box(element);
            const x = to.left - from.left, y = to.top - from.top;
            const ahead = x * dx + y * dy, aside = Math.abs(x * dy) + Math.abs(y * dx);
            if (ahead < 8 || dx && aside > from.height / 2) continue;
            const far = ahead + aside * 2;
            if (far < least) [best, least] = [element, far];
        }
        return go(best);
    }

    // The rows from top to bottom, one column after the other
    const fields = () => [...group().panel.querySelectorAll('.row')]
        .map(row => ({ box: row.getBoundingClientRect(), field: row.querySelector('input, select') }))
        .sort((a, b) => Math.abs(a.box.left - b.box.left) > 8 ? a.box.left - b.box.left : a.box.top - b.box.top)
        .map(row => row.field);

    /* Pressing */

    function press(button, repeated) {
        use(true);
        if (!$('ask').open && !$('app').hidden) {
            if (button === 'lb' || button === 'rb') {
                $(button === 'lb' ? 'previous' : 'next').click();
                goHome = !home();
                return;
            }
            if (controllers[tab]?.press?.(button, repeated)) return;
        }
        if ($('ask').open) inQuestion(button);
        else if ($('app').hidden) atLogin(button);
        else if (!panel().contains(active()) && active() !== $('logout')) home();
        else if (active() === $('logout')) atLogout(button);
        else if (tab === 'settings') inSettings(button);
        else if (tab === 'characters') inCharacters(button);
        else if (tab === 'match') inMatch(button);
        else if (lists()) inLists(button);
        else if (button === 'a') active().click();
    }

    const answers = () => [$('ask-input'), $('ask').querySelector('[value="cancel"]'), $('ask-ok')];

    function inQuestion(button) {
        const [field, cancel] = answers();
        if (button === 'b') {
            if (active() === field) go(cancel);
            else $('ask').close('cancel');
        } else if (button === 'a') {
            if (active() !== field && $('ask').contains(active())) active().click();
        } else if (button === 'up' || button === 'left') along(answers(), -1);
        else if (button === 'down' || button === 'right') along(answers(), 1) || !$('ask').contains(active()) && go(cancel);
    }

    function atLogin(button) {
        const field = $('password'), enter = $('login-form').querySelector('button');
        if (button === 'a' && active() === enter) enter.click();
        else if (button === 'b' || button === 'down' || button === 'right') go(enter);
        else if (button === 'up' || button === 'left') go(field);
    }

    function atLogout(button) {
        if (button === 'a') active().click();
        else if (tab === 'settings' && button === 'up') go($('reset-all'));
        else if (button === 'b' || button === 'up' || button === 'left') home();
    }

    function inSettings(button) {
        if (menu().includes(active())) {
            const inGroups = $('group-menu').contains(active());
            if (button === 'up' || button === 'down') {
                // As in the game the group is shown at once
                if (along(menu(), button === 'up' ? -1 : 1) && $('group-menu').contains(active())) active().click();
            } else if (button === 'a' && !inGroups) active().click();
            else if (button === 'a' || button === 'right') go(seen(selected.input) && !selected.input.disabled
                ? selected.input : fields().find(field => !field.disabled));
            else if (button === 'b' && !inGroups) home();
            return;
        }

        if (button === 'b') home();
        else if (button === 'y') selected.reset.click();
        else if (button === 'up' || button === 'down') along(fields(), button === 'up' ? -1 : 1);
        else if (button === 'left' || button === 'right') selected.step(button === 'left' ? -1 : 1);
        else if (button === 'a') {
            const setting = selected.setting;
            if (setting.isSwitch) selected.input.click();
            else if (setting.choices) selected.step(selected.atEnd()[1] ? 1 - setting.choices.length : 1);
        }
    }

    // Names on the left as the groups of the settings, the values of the chosen one and "Save" on the right
    function inCharacters(button) {
        const names = $('character-menu');
        const inputs = () => [...difficultyRows.values()].map(entry => entry.input);
        const all = () => [...inputs(), $('difficulty-save')];
        if (names.contains(active())) {
            if (button === 'up' || button === 'down') {
                if (along([...names.children, $('logout')], button === 'up' ? -1 : 1) && names.contains(active())) {
                    active().click();
                }
            } else if (button === 'a' || button === 'right') go(inputs().find(input => !input.disabled));
            return;
        }

        const entry = [...difficultyRows.values()].find(e => e.input === active());
        if (button === 'b') home();
        else if (button === 'up' || button === 'down') along(all(), button === 'up' ? -1 : 1);
        else if (entry && (button === 'left' || button === 'right')) entry.step(button === 'left' ? -1 : 1);
        else if (button === 'a' && active() === $('difficulty-save')) active().click();
    }

    // The rules from top to bottom, and the timeline below them, which up and down scroll
    const matchFields = () => [...matchRows.values()].map(entry => entry.input).filter(input => !input.disabled);

    function inMatch(button) {
        const timeline = panel().querySelector('.timeline');
        const all = [...matchFields(), ...(timeline ? [timeline] : [])];
        const entry = [...matchRows.values()].find(e => e.input === active());
        if (button === 'b') go($('tab-match'));
        else if (button === 'up' || button === 'down') {
            const by = button === 'up' ? -40 : 40;
            if (active() === timeline && !(button === 'up' && timeline.scrollTop === 0)) timeline.scrollBy(0, by);
            else if (!along(all, button === 'up' ? -1 : 1) && button === 'down') panel().querySelector('.scroll').scrollBy(0, by);
        } else if (entry && (button === 'left' || button === 'right')) entry.step(button === 'left' ? -1 : 1);
    }

    function inLists(button) {
        const list = lists();
        const actions = [...list.details.querySelectorAll('button')];
        const entry = list.items.get(list.key)?.element;
        if (list.details.contains(active())) {
            if (button === 'a') active().click();
            else if (button === 'b' || button === 'left') go(entry);
            else if (button === 'up' || button === 'down') along(actions, button === 'up' ? -1 : 1);
            return;
        }

        const inside = () => go(actions.find(b => !b.disabled));
        if (button === 'a') inside();
        else if (DIRECTIONS.includes(button)) {
            if (beside([...list.items.values()].map(item => item.element), button)) return;
            if (button === 'right') inside();
            else if (button === 'down') go($('logout'));
        }
    }

    /* Hints: which button does what, only while a controller is in use */

    const hints = make('div', 'hints');
    hints.setAttribute('aria-hidden', 'true');

    function hint() {
        const asking = $('ask').open, login = $('app').hidden;
        const own = !asking && !login && controllers[tab]?.hints;
        const text = isText(active());
        const row = !asking && !login && tab === 'settings' && selected?.row.contains(active());
        let list;
        if (text) list = [['pad-right', t('login.hint_leave_field')]];
        else if (own) list = [...typeof own === 'function' ? own() : own];
        else if (row) list = [['pad-move', t('controller.change')], ['pad-up', t('controller.reset')], ['pad-right', t('controller.back')]];
        else if (asking) list = [['pad-down', t('login.hint_select')], ['pad-right', t('controller.cancel')]];
        else if (login) list = [['pad-down', t('login.hint_select')]];
        else {
            list = [['pad-down', t('login.hint_select')]];
            if (lists()?.details.contains(active()) || active() === $('logout')) list.push(['pad-right', t('controller.back')]);
        }
        if (!asking && !login) list.push(['pad-shoulders', t('controller.section')]);

        const host = asking ? $('ask').querySelector('form') : login ? $('login').querySelector('.gate') : $('app');
        const key = JSON.stringify(list) + text;
        if (hints.parentElement !== host) host.append(hints);
        else if (key === shownHints) return;
        shownHints = key;
        hints.replaceChildren(...text ? [make('p', '', t('login.hint_type'))] : [], ...list.map(([name, words]) => {
            const wide = name === 'pad-shoulders' || name === 'pad-triggers';
            const element = make('span', '');
            element.append(ink(name, wide ? 48 : 32, 32, wide ? 'wide' : ''), words);
            return element;
        }));
    }

    /* Coming and going */

    window.addEventListener('gamepadconnected', start);
    document.addEventListener('visibilitychange', forget);
    window.addEventListener('blur', forget);
    // Back to mouse, finger or keyboard
    window.addEventListener('pointermove', event => {
        if (event.movementX || event.movementY) use(false);
    });
    window.addEventListener('pointerdown', () => use(false));
    window.addEventListener('keydown', event => {
        if (event.isTrusted && !isText(active())) use(false);
    });
    start();
})();
