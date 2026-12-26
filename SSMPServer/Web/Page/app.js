'use strict';

// Names of players, characters and worlds are not to be trusted: they only ever go into textContent.

const $ = id => document.getElementById(id);
const rows = new Map();
let csrf = '';
let tab = 'settings';
let timer = 0;
let pending = 0;          // changes on their way
let changes = 0;          // counts changes, so that an older state is not shown over a newer one
let queue = Promise.resolve();
let shownPlayers = '';
let shownWorlds = '';
let polls = 0;
let lastChange = null;    // the last one in the queue, if it is a value that has not been sent yet

// A section can handle a controller itself: controllers.map = { hints, press, frame }, see pad.js
const controllers = {};

function make(tag, className, text) {
    const element = document.createElement(tag);
    if (className) element.className = className;
    if (text !== undefined) element.textContent = text;
    return element;
}

// A drawing from ink.svg
function ink(name, width, height, className) {
    const space = 'http://www.w3.org/2000/svg';
    const svg = document.createElementNS(space, 'svg');
    svg.setAttribute('viewBox', `0 0 ${width} ${height}`);
    svg.setAttribute('aria-hidden', 'true');
    if (className) svg.setAttribute('class', className);
    const use = document.createElementNS(space, 'use');
    use.setAttribute('href', '/ink.svg#' + name);
    svg.append(use);
    return svg;
}

const divider = () => ink('divider', 240, 20, 'divider');

// The marks at the corners of whatever is selected; new ones each time, so that they unfold
function mark(element, on) {
    element.classList.toggle('on', on);
    for (const old of element.querySelectorAll(':scope > .mark')) old.remove();
    if (on) element.append(ink('mark-a', 44, 36, 'mark a'), ink('mark-b', 44, 36, 'mark b'));
}

// A word to press has an ornament on both sides
function dress(element) {
    element.append(ink('beside', 34, 26, 'side a'), ink('beside', 34, 26, 'side b'));
}

function button(text, onClick, className, label) {
    const element = make('button', className, text);
    element.type = 'button';
    if (element.classList.contains('word')) dress(element);
    if (label) element.setAttribute('aria-label', label);
    element.addEventListener('click', onClick);
    return element;
}

let toastTimer = 0;
function toast(message, bad) {
    const element = $('toast');
    element.textContent = message;
    element.className = bad ? 'bad' : '';
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => element.textContent = '', bad ? 8000 : 3000);
}

async function request(path, body) {
    const options = { credentials: 'same-origin' };
    if (body !== undefined) {
        options.method = 'POST';
        options.headers = { 'Content-Type': 'application/json', 'X-CSRF-Token': csrf };
        options.body = JSON.stringify(body);
    }
    let response;
    try {
        response = await fetch(path, options);
    } catch {
        return { status: 0, data: { message: 'The server isn\'t answering.' } };
    }
    let data = {};
    try { data = await response.json(); } catch { /* not ours */ }
    return { status: response.status, data };
}

// One after the other, so that the last press wins
function change(path, body, quiet) {
    pending++;
    changes++;
    lastChange = path === '/api/setting' ? body : null;
    queue = queue.then(async () => {
        if (lastChange === body) lastChange = null;
        const { status, data } = await request(path, body);
        pending--;
        if (status === 401 && path !== '/api/login') showLogin('Please log in again.');
        else if (status !== 200) toast(data.message || 'That did not work.', true);
        else if (!quiet) toast(data.message);
        shownWorlds = '';
        await refresh();
    });
    return queue;
}

// A value that changes again before it was sent is sent once
function changeSetting(id, value) {
    if (lastChange?.id === id) {
        lastChange.value = value;
        changes++;
    } else change('/api/setting', { id, value }, true);
}

function showLogin(message) {
    clearTimeout(timer);
    csrf = '';
    $('app').hidden = true;
    $('login').hidden = false;
    $('login-error').textContent = message || '';
    if ($('ask').open) $('ask').close('cancel');
    $('password').focus();
}

async function refresh() {
    clearTimeout(timer);
    const before = changes;
    const { status, data } = await request('/api/state');
    if (status === 401) {
        if (!$('app').hidden || $('login').hidden) showLogin('');
        return;
    }

    if (status === 200) {
        csrf = data.csrf;
        $('login').hidden = true;
        $('app').hidden = false;
        if (before === changes && pending === 0) show(data);
        if ((tab === 'world' || tab === 'characters') && (shownWorlds === '' || ++polls % 5 === 0)) await loadWorlds();
    } else {
        $('status').textContent = data.message || 'The server isn\'t answering.';
    }
    clearTimeout(timer);
    timer = setTimeout(refresh, 2000);
}

function show(state) {
    const count = state.players.length;
    $('status').textContent = $('status').title = `${count} ${count === 1 ? 'player' : 'players'} online`
        + ` · ${state.world === null ? 'no world' : 'world ' + state.world} · SSMP Server ${state.version}`;
    $('warning').hidden = !state.diskError;
    $('warning').textContent = state.diskError ? `The world is NOT being saved right now: ${state.diskError}` : '';
    if (rows.size === 0) buildSettings(state.settings);
    for (const setting of state.settings) updateRow(setting);
    showWorldRules(state.gamemode);
    showMatch(state.hunt);
    $('tab-match').hidden = !state.hunt;
    if (!state.hunt && tab === 'match') select('players');
    $('tab-characters').hidden = state.world === null;
    if (state.world === null && tab === 'characters') select('players');
    if (state.picture !== face) showFace(state.picture);
    $('tab-map').hidden = !state.map;
    if (!state.map && tab === 'map') select('players');
    showPlayers(state.players);
    showMap(state);
}

/* Settings: groups on the left, their rows in the middle, the selected row explained on the right */

const groups = new Map();   // name -> { panel, choose, last }
let selected = null;        // the entry of the selected row

function buildSettings(settings) {
    for (const setting of settings) {
        let group = groups.get(setting.group);
        if (!group) {
            const panel = make('div', 'rows');
            panel.id = 'group-' + groups.size;
            panel.setAttribute('role', 'group');
            panel.setAttribute('aria-label', setting.group);
            const choose = button(setting.group, () => showGroup(setting.group), 'word');
            choose.setAttribute('aria-controls', panel.id);
            group = { panel, choose, last: null };
            groups.set(setting.group, group);
            $('group-menu').append(choose);
            $('groups').append(panel);
        }
        if (setting.section && setting.section !== group.section) {
            group.panel.append(buildSection(setting));
            group.section = setting.section;
        }
        const entry = buildRow(setting);
        group.last ??= entry;
        group.panel.append(entry.row);
    }
    // A long list of numbers stands in two columns where there is room
    for (const { panel } of groups.values()) panel.classList.toggle('many', panel.children.length > 12);
    for (const setting of settings) updateRow(setting);
    showGroup(settings[0].group);
}

function buildSection(setting) {
    const section = make('div', 'section');
    section.append(make('h2', '', setting.section), divider());
    if (setting.sectionHelp) section.append(make('p', 'note', setting.sectionHelp));
    return section;
}

function showGroup(name) {
    for (const [other, { panel, choose }] of groups) {
        panel.hidden = other !== name;
        choose.setAttribute('aria-current', String(other === name));
    }
    $('groups').parentElement.scrollTop = 0;
    selectRow(groups.get(name).last);
}

function selectRow(entry) {
    if (entry === selected) return;
    if (selected) mark(selected.row, false);
    selected = entry;
    groups.get(entry.setting.group).last = entry;
    mark(entry.row, true);
    explain();
}

const shown = (setting, value) => setting.isSwitch ? (value === 'true' ? 'On' : 'Off')
    : setting.choices ? setting.choices[Number(value)] : value;

function explain() {
    const setting = selected.setting;
    const parts = [make('h3', '', setting.name), divider(), make('p', 'help', setting.help)];
    if (isLocked(setting) || isOff(setting)) parts.push(make('p', 'needs', selected.needs.textContent));
    if (setting.choices) {
        const list = make('ul', 'choices');
        setting.choices.forEach((choice, index) =>
            list.append(make('li', String(index) === setting.value ? 'now' : '', choice)));
        parts.push(list);
    }
    const facts = make('dl');
    const fact = (name, value) => facts.append(make('dt', '', name), make('dd', '', value));
    if (!setting.isSwitch && !setting.choices) fact('Allowed', `${setting.min} to ${setting.max}`);
    fact('Default', shown(setting, setting.def));
    parts.push(facts);
    $('setting-details').replaceChildren(...parts);
}

function buildRow(setting) {
    const id = 'set-' + setting.id;
    const row = make('div', 'row');
    const name = make('span', 'name', setting.name);
    name.id = id + '-name';
    // Read out with the control; to be seen in the details
    const help = make('p', '', `${setting.help} Default: ${shown(setting, setting.def)}.`);
    help.id = id + '-help';
    const needs = make('p');
    needs.id = id + '-needs';
    help.hidden = needs.hidden = true;

    const entry = { setting, row, needs, dirty: false };
    const control = make('div', 'control');
    const send = value => {
        entry.dirty = false;
        entry.setting.value = String(value);
        showRow(entry);
        changeSetting(setting.id, String(value));
    };

    let input;
    if (setting.isSwitch) {
        control.classList.add('switch');
        input = make('input');
        input.type = 'checkbox';
        input.setAttribute('role', 'switch');
        entry.word = make('span', 'state');
        entry.word.setAttribute('aria-hidden', 'true');
        control.append(input, entry.word);
        input.addEventListener('change', () => send(input.checked));
        entry.step = direction => {
            if (!input.disabled && input.checked !== direction > 0) input.click();
        };
    } else {
        let min = setting.min, max = setting.max, step = setting.step;
        if (setting.choices) {
            [min, max, step] = [0, setting.choices.length - 1, 1];
            input = make('select');
            setting.choices.forEach((choice, index) => {
                const option = make('option', '', choice);
                option.value = String(index);
                input.append(option);
            });
            input.addEventListener('change', () => send(input.value));
        } else {
            input = make('input');
            input.type = 'number';
            input.min = min;
            input.max = max;
            input.step = step;
            input.inputMode = step < 1 ? 'decimal' : 'numeric';
            input.addEventListener('input', () => entry.dirty = true);
            input.addEventListener('change', () => {
                // An empty or broken field goes back to what it was
                if (input.value === '') {
                    entry.dirty = false;
                    input.value = entry.setting.value;
                } else send(input.value);
            });
            input.addEventListener('blur', () => entry.dirty = false);
        }
        const press = direction => {
            if (input.disabled) return;
            const now = Number(entry.setting.value);
            const next = Math.min(max, Math.max(min, now + direction * step));
            const rounded = Math.round(next * 1000) / 1000;
            if (rounded === now) return;
            input.value = rounded;
            send(rounded);
        };
        entry.step = press;
        // For the mouse and the finger; the keyboard has the arrow keys of the field itself
        const arrow = (direction, label) => {
            const element = button('', () => press(direction), 'arrow', `${label}: ${setting.name}`);
            element.tabIndex = -1;
            element.append(ink('arrow', 20, 24));
            return element;
        };
        entry.atEnd = () => [Number(entry.setting.value) <= min, Number(entry.setting.value) >= max];
        entry.less = arrow(-1, setting.choices ? 'Previous' : 'Less');
        entry.more = arrow(1, setting.choices ? 'Next' : 'More');
        control.append(entry.less, input, entry.more);
        row.classList.add(setting.choices ? 'choice' : 'number');
    }

    input.id = id;
    input.setAttribute('aria-labelledby', name.id);
    input.setAttribute('aria-describedby', `${help.id} ${needs.id}`);
    entry.input = input;
    entry.reset = button('', () => {
        input.focus();
        change('/api/setting/reset', { id: setting.id }, true);
    }, 'reset', 'Reset ' + setting.name);
    entry.reset.title = 'Back to the default: ' + shown(setting, setting.def);
    entry.reset.append(ink('e-reset', 24, 24));
    row.append(name, control, entry.reset, help, needs);
    row.addEventListener('focusin', () => selectRow(entry));
    row.addEventListener('click', () => selectRow(entry));
    // Only when the mouse really moves, not when the list moves under it
    row.addEventListener('pointermove', event => {
        if (event.pointerType === 'mouse' && (event.movementX || event.movementY)) selectRow(entry);
    });
    rows.set(setting.id, entry);
    return entry;
}

function updateRow(setting) {
    const entry = rows.get(setting.id);
    if (!entry) return;
    const news = entry.setting.value !== setting.value || entry.setting.lock !== setting.lock;
    entry.setting = setting;
    if (!entry.dirty) {
        if (setting.isSwitch) entry.input.checked = setting.value === 'true';
        else if (entry.input.value !== setting.value) entry.input.value = setting.value;
    }
    if (news || !entry.shown) showRow(entry);
}

function isOff(setting) {
    const parent = setting.parent && rows.get(setting.parent);
    return !!parent && parent.setting.value !== 'true';
}

// Chosen when the world was created, or decided by its gamemode
const isLocked = setting => setting.lock !== 'open';

// Greyed without its parent or when locked; reset only where there is something to reset
function showRow(entry) {
    const setting = entry.setting;
    const locked = isLocked(setting);
    const off = locked || isOff(setting);
    entry.shown = true;
    entry.row.classList.toggle('off', off);
    entry.row.classList.toggle('locked', locked);
    entry.needs.textContent = locked ? 'Set when the world was created.'
        : off ? `Turn on "${rows.get(setting.parent).setting.name}" to use this.` : '';
    entry.input.disabled = off;
    entry.reset.disabled = off || setting.value === setting.def;
    if (entry.word) entry.word.textContent = shown(setting, setting.value);
    if (entry.less) {
        const [first, last] = entry.atEnd();
        entry.less.setAttribute('aria-disabled', String(off || first));
        entry.more.setAttribute('aria-disabled', String(off || last));
    }
    if (entry === selected) explain();
    for (const other of rows.values()) {
        if (other.setting.parent === setting.id) showRow(other);
    }
}

/* Questions */

const usesPad = () => document.documentElement.classList.contains('pad');

function ask({ title, text, label, value, match, ok, danger }) {
    const dialog = $('ask');
    const input = $('ask-input');
    const accept = $('ask-ok');
    $('ask-title').textContent = title;
    $('ask-text').textContent = text;
    $('ask-field').hidden = label === undefined;
    $('ask-label').textContent = label || '';
    input.value = value || '';
    input.required = label !== undefined;
    accept.className = danger ? 'word danger' : 'word';
    accept.textContent = ok;
    dress(accept);
    const check = () => accept.disabled = match !== undefined && input.value !== match;
    input.oninput = check;
    check();
    dialog.returnValue = 'cancel';
    dialog.showModal();
    // A controller starts on the harmless answer
    if (usesPad()) dialog.querySelector('[value="cancel"]').focus();
    else if (label !== undefined) input.focus();
    return new Promise(resolve => dialog.addEventListener(
        'close', () => resolve(dialog.returnValue === 'ok' ? input.value : null), { once: true }
    ));
}

/* Players: Hornet's face, which the server gets from the game of one of them, until then a figure. As she looks the
   same for everybody, a ring in the colour of the player is around it */

const playerColours = ['#ffc857', '#6fd3ff', '#ff8f7a', '#9be37d', '#d6a4ff', '#ffb3d9', '#5fe3c4', '#e9e36a', '#a9b8ff', '#ffb27a'];
const playerColour = player => playerColours[player.id % playerColours.length];
let face = null;        // the number of the picture

function portrait(className, colour) {
    const element = make('span', 'portrait ' + (className || ''));
    if (colour) element.style.setProperty('--player', colour);
    fillPortrait(element);
    return element;
}

function fillPortrait(element) {
    if (face === null) return element.replaceChildren(ink('e-one', 40, 40));
    const image = make('img');
    image.alt = '';
    image.draggable = false;
    image.addEventListener('error', () => element.replaceChildren(ink('e-one', 40, 40)));
    image.src = '/api/picture?' + face;
    element.replaceChildren(image);
}

function showFace(number) {
    face = number;
    document.querySelectorAll('.portrait').forEach(fillPortrait);
}

/* Lists: entries on the left, the selected one with its actions on the right */

class Lists {
    // One entry is selected in all the containers together
    constructor(details, ...containers) {
        this.details = details;
        this.containers = containers;
        this.items = new Map();
        this.key = null;
        for (const container of containers) {
            container.setAttribute('role', 'listbox');
            container.addEventListener('keydown', event => this.move(event));
        }
    }

    // [container, items, text if there are none]; the focus stays where it was
    fill(...parts) {
        const focused = this.containers.some(c => c.contains(document.activeElement)) ? 'entry'
            : this.details.contains(document.activeElement) ? document.activeElement.dataset.key : null;
        this.items.clear();
        for (const [container, items, empty] of parts) {
            container.replaceChildren(...items.map(item => this.entry(item)));
            container.hidden = items.length === 0;
            container.nextElementSibling?.classList.contains('empty') && container.nextElementSibling.remove();
            if (items.length === 0) container.after(make('p', 'empty', empty));
        }
        const there = this.items.has(this.key);
        this.select(there ? this.key : this.items.keys().next().value);
        if (!focused) return;
        const same = [...this.details.querySelectorAll('button')].find(b => b.dataset.key === focused && !b.disabled);
        (there && same || this.items.get(this.key)?.element)?.focus();
    }

    entry(item) {
        const element = make('div', 'entry');
        element.setAttribute('role', 'option');
        const text = make('div', 'text');
        text.append(make('p', 'kind ' + (item.colour || ''), item.kind), make('p', 'title', item.name));
        if (item.line) text.append(make('p', 'sub', item.line));
        if (item.hint) element.title = item.hint;
        element.append(item.emblem ? ink(item.emblem, 40, 40, 'emblem') : portrait('emblem', item.ring), text);
        element.addEventListener('focus', () => this.select(item.key));
        element.addEventListener('click', () => element.focus());
        this.items.set(item.key, { ...item, element });
        return element;
    }

    select(key) {
        this.key = key;
        for (const [other, { element }] of this.items) {
            const on = other === key;
            element.setAttribute('aria-selected', String(on));
            if (element.classList.contains('on') !== on) mark(element, on);
            // Tab goes from the selected entry straight to its actions
            element.tabIndex = on ? 0 : -1;
        }
        const item = this.items.get(key);
        this.details.hidden = !item;
        if (!item || this.drawn === item) return;
        this.drawn = item;
        const actions = make('div', 'actions');
        actions.append(...item.actions);
        this.details.replaceChildren(make('h3', '', item.name), divider(),
            ...item.lines.map(line => make('p', '', line)), ...item.actions.length ? [actions] : []);
    }

    move(event) {
        const all = [...this.items.values()].map(item => item.element);
        const now = all.indexOf(document.activeElement);
        const step = { ArrowUp: -1, ArrowLeft: -1, ArrowDown: 1, ArrowRight: 1 }[event.key];
        const next = step ? now + step : event.key === 'Home' ? 0 : event.key === 'End' ? all.length - 1 : -1;
        if (now < 0 || !step && next < 0) return;
        event.preventDefault();
        all[next]?.focus();
    }
}

const playerLists = new Lists($('player-details'), $('players'));
const worldLists = new Lists($('world-details'), $('characters'), $('worlds'));

function action(text, name, key, onClick, className, disabled) {
    const element = button(text, onClick, 'word ' + (className || ''), `${text} ${name}`);
    element.dataset.key = key;
    element.disabled = !!disabled;
    return element;
}

function showPlayers(players) {
    // Not again for every step they take
    const json = JSON.stringify(players, ['id', 'name', 'team', 'admin', 'area', 'scene']);
    if (json === shownPlayers) return;
    shownPlayers = json;

    playerLists.fill([$('players'), players.map(player => {
        const act = (what, extra) => change('/api/player', { id: player.id, name: player.name, action: what }, extra);
        const confirmed = async (what, title, text) => {
            if (await ask({ title, text, ok: title, danger: true }) !== null) act(what);
        };
        const room = player.area || 'Not in the game yet';
        const team = player.team !== 'None' ? 'Team ' + player.team : '';
        return {
            key: String(player.id), name: player.name, ring: playerColour(player),
            kind: player.admin ? 'Admin' : 'Player', colour: player.admin ? 'ochre' : '',
            line: [room, team].filter(Boolean).join(' · '), hint: player.scene && 'Room: ' + player.scene,
            lines: [room, team, player.admin ? 'Is an admin on this server.' : ''].filter(Boolean),
            actions: [
                action(player.admin ? 'Remove admin' : 'Make admin', player.name, 'admin' + player.id,
                    () => act(player.admin ? 'unadmin' : 'admin')),
                action('Kick', player.name, 'kick' + player.id,
                    () => confirmed('kick', 'Kick', `Kick ${player.name} from the server? They can join again right away.`)),
                action('Ban', player.name, 'ban' + player.id,
                    () => confirmed('ban', 'Ban',
                        `Ban ${player.name}? They can't come back until you type "unban" in the server's window.`),
                    'danger')
            ]
        };
    }), 'Nobody is online right now.']);
}

/* The gamemode and rules of the world, to read */

let shownRules = '';

function showWorldRules(world) {
    const json = JSON.stringify(world);
    if (json === shownRules) return;
    shownRules = json;

    $('mode-title').textContent = world?.mode || '';
    const rules = world?.rules || [];
    $('mode-note').hidden = rules.length === 0;
    const parts = [];
    let group = '';
    for (const rule of rules) {
        if (rule.group !== group) parts.push(make('h3', '', group = rule.group));
        const name = make('dt', '', rule.name);
        name.title = rule.help;
        parts.push(name, make('dd', '', rule.value));
    }
    $('world-rules').replaceChildren(...parts);
}

/* Manhunt: the phase, the teams, the rules (changeable in the lobby) and the recap of the last match */

const matchRows = new Map();
let shownMatch = '';
let shownRecap = '';

const phases = { lobby: 'In the lobby', loading: 'Starting', running: 'Running', paused: 'Paused' };

function matchRow(rule) {
    const row = make('div', 'row choice');
    const name = make('span', 'name', rule.name);
    name.id = 'match-' + rule.id + '-name';
    name.title = rule.help;
    const input = make('select');
    input.id = 'match-' + rule.id;
    input.setAttribute('aria-labelledby', name.id);
    const send = () => change('/api/hunt', { id: rule.id, value: input.value }, true);
    const step = direction => {
        if (input.disabled) return;
        const next = input.options[input.selectedIndex + direction];
        if (!next) return;
        input.value = next.value;
        send();
    };
    const arrow = (direction, label) => {
        const element = button('', () => step(direction), 'arrow', `${label}: ${rule.name}`);
        element.tabIndex = -1;
        element.append(ink('arrow', 20, 24));
        return element;
    };
    const control = make('div', 'control');
    control.append(arrow(-1, 'Previous'), input, arrow(1, 'Next'));
    input.addEventListener('change', send);
    row.addEventListener('focusin', () => {
        for (const other of matchRows.values()) mark(other.row, other.row === row);
    });
    row.append(name, control);
    return { row, input, step };
}

function fillMatchRow(entry, options, value, editable) {
    const key = JSON.stringify(options);
    if (entry.input.dataset.options !== key) {
        entry.input.dataset.options = key;
        entry.input.replaceChildren(...options.map(o => {
            const option = make('option', '', o.label);
            option.value = o.value;
            option.disabled = o.value === 'custom';
            return option;
        }));
    }
    entry.input.value = value;
    entry.input.disabled = !editable;
    entry.row.classList.toggle('off', !editable);
}

function showMatch(hunt) {
    const json = JSON.stringify(hunt);
    if (json === shownMatch) return;
    shownMatch = json;
    if (!hunt) return;

    $('match-title').textContent = phases[hunt.phase];
    const time = hunt.clock && (hunt.limit ? `${hunt.clock} of ${hunt.limit}` : hunt.clock);
    $('match-note').textContent = [`Goal: ${hunt.goal}`, time, hunt.note].filter(Boolean).join(' · ');

    $('match-teams').replaceChildren(...hunt.teams.map(team => {
        const column = make('div', 'team ' + team.team);
        column.append(make('h3', '', team.name));
        const list = make('ul');
        for (const player of team.players) {
            const item = make('li', '', (player.order ? player.order + '. ' : '') + player.name);
            if (player.role) item.append(make('span', 'role', ' ' + player.role));
            list.append(item);
        }
        column.append(team.players.length ? list : make('p', 'empty', 'Nobody'));
        return column;
    }));

    $('match-rules-note').textContent = hunt.editable ? 'Changes count for the next match.' : 'Locked during the match.';
    const presets = [...hunt.presets.map(p => ({ value: p.id, label: p.name })), { value: 'custom', label: 'Custom' }];
    let refocus = '';
    const rules = [{ id: 'preset', group: '', name: 'Preset', help: 'A set of rules.', options: presets, value: hunt.preset },
        ...hunt.rules];
    // Some rules only show beside certain others
    if ([...matchRows.keys()].join() !== rules.map(r => r.id).join()) {
        const focused = document.activeElement?.id;
        matchRows.clear();
        $('match-rules').replaceChildren();
        let group = '';
        for (const rule of rules) {
            if (rule.group !== group) $('match-rules').append(make('h3', '', group = rule.group));
            const entry = matchRow(rule);
            matchRows.set(rule.id, entry);
            $('match-rules').append(entry.row);
        }
        if (focused?.startsWith('match-')) refocus = focused;
    }
    for (const rule of rules) fillMatchRow(matchRows.get(rule.id), rule.options, rule.value, hunt.editable);
    if (refocus) $(refocus)?.focus();

    showRecap(hunt.recap);
}

function showRecap(recap) {
    const json = JSON.stringify(recap);
    if (json === shownRecap) return;
    shownRecap = json;
    if (!recap) return $('match-recap').replaceChildren();

    const tables = make('div', 'recap-tables');
    for (const data of recap.tables) {
        const table = make('table');
        const head = make('tr');
        head.append(make('th', data.team, data.name), ...data.columns.map(column => make('th', '', column)));
        for (const cell of head.children) cell.scope = 'col';
        const body = make('tbody');
        for (const player of data.players) {
            const row = make('tr');
            const name = make('th', data.team, player.name + (player.turned ? ' (turned)' : ''));
            name.scope = 'row';
            row.append(name, ...player.values.map(value => make('td', '', value)));
            body.append(row);
        }
        const top = make('thead');
        top.append(head);
        table.append(top, body);
        tables.append(table);
    }
    tables.append(make('p', 'note', recap.legend));
    const highlights = make('ul', 'highlights');
    highlights.append(...recap.highlights.map(text => make('li', '', text)));
    const timeline = make('ol', 'timeline');
    timeline.tabIndex = 0;
    timeline.setAttribute('aria-label', 'Timeline');
    for (const event of recap.events) {
        const item = make('li');
        item.append(make('span', 'at', event.at), make('span', '', event.text));
        timeline.append(item);
    }
    $('match-recap').replaceChildren(make('h2', '', 'Last match'), divider(),
        make('p', 'winner', recap.winner), make('p', 'note', `${recap.how} Length ${recap.length}.`),
        highlights, tables, make('h3', '', 'Timeline'), timeline);
}

/* Characters: names on the left, the difficulty of the chosen one in the middle. Changes are sent with "Save", not
   with every press: each one is told to everybody and written down */

const lives = { bound: 'Dead', fallen: 'Dead for good' };
const day = text => new Date(text).toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: 'numeric' });
let characterData = null;
let characterId = null;
let draft = null;          // what is chosen but not saved: { id, values }
const difficultyRows = new Map();

const chosenCharacter = () => characterData?.characters.find(c => c.id === characterId);

const matching = values => characterData.difficulty.presets
    .find(preset => Object.keys(values).every(key => preset.values[key] === values[key]));

// The values on the page: the draft, the saved ones, or Normal for a character without any
function shownValues(character) {
    if (draft?.id === character.id) return draft.values;
    return character.difficulty || characterData.difficulty.presets[0].values;
}

function showCharacters(data) {
    characterData = data;
    const characters = data.characters;
    if (!characters.some(c => c.id === characterId)) characterId = characters[0]?.id ?? null;
    const saved = chosenCharacter();
    if (draft && (draft.id !== characterId || saved?.difficulty
        && Object.keys(draft.values).every(key => draft.values[key] === saved.difficulty[key]))) draft = null;

    const menu = $('character-menu');
    const focused = menu.contains(document.activeElement) ? document.activeElement.dataset.id : null;
    menu.replaceChildren(...characters.map(c => {
        const element = button(c.name, () => chooseCharacter(c.id), 'word');
        element.dataset.id = c.id;
        element.setAttribute('aria-current', String(c.id === characterId));
        return element;
    }));
    if (focused) [...menu.children].find(e => e.dataset.id === focused)?.focus();
    if (difficultyRows.size === 0) buildDifficulty(data.difficulty);
    showDifficulty();
}

function chooseCharacter(id) {
    characterId = id;
    draft = null;
    for (const element of $('character-menu').children) {
        element.setAttribute('aria-current', String(element.dataset.id === id));
    }
    showDifficulty();
}

function difficultyChanged(id, value) {
    const character = chosenCharacter();
    if (!character) return;
    const values = id === 'preset'
        ? { ...characterData.difficulty.presets.find(p => p.id === value).values }
        : { ...shownValues(character), [id]: value };
    draft = { id: character.id, values };
    showDifficulty();
}

function buildDifficulty(choices) {
    const preset = { id: 'preset', name: 'Preset', help: 'How hard the game is for this character.',
        options: [...choices.presets.map(p => ({ value: p.id, label: p.name })), { value: 'custom', label: 'Custom' }] };
    for (const setting of [preset, ...choices.settings]) {
        const row = make('div', 'row choice');
        const name = make('span', 'name', setting.name);
        name.id = 'difficulty-' + setting.id + '-name';
        const input = make('select');
        input.id = 'difficulty-' + setting.id;
        input.setAttribute('aria-labelledby', name.id);
        const step = direction => {
            if (input.disabled) return;
            const options = [...input.options].filter(o => !o.disabled);
            const next = options[options.findIndex(o => o.value === input.value) + direction];
            if (!next) return;
            input.value = next.value;
            difficultyChanged(setting.id, next.value);
        };
        const arrow = (direction, label) => {
            const element = button('', () => step(direction), 'arrow', `${label}: ${setting.name}`);
            element.tabIndex = -1;
            element.append(ink('arrow', 20, 24));
            return element;
        };
        const control = make('div', 'control');
        control.append(arrow(-1, 'Previous'), input, arrow(1, 'Next'));
        input.addEventListener('change', () => difficultyChanged(setting.id, input.value));
        row.append(name, control);
        $('difficulty').append(row);
        difficultyRows.set(setting.id, { setting, row, input, step });
    }
}

function showDifficulty() {
    const character = chosenCharacter();
    const editable = !!characterData?.difficulty.editable;
    $('no-characters').hidden = !!character;
    $('difficulty').hidden = $('difficulty-save').hidden = $('character-details').hidden = !character;
    $('difficulty-note').textContent = editable ? 'Admins can change the difficulty in a Standard world.'
        : 'Set for good when the character was made.';
    if (!character) return;

    const values = shownValues(character);
    const preset = matching(values);
    for (const [id, { setting, row, input }] of difficultyRows) {
        const value = id === 'preset' ? preset?.id ?? 'custom' : values[id];
        const options = setting.options.map(o => [o.value, o.label]);
        // A value from a command, between the steps
        if (!options.some(([v]) => v === value)) options.push([value, value]);
        const key = JSON.stringify(options);
        if (input.dataset.options !== key) {
            input.dataset.options = key;
            input.replaceChildren(...options.map(([v, label]) => {
                const option = make('option', '', label);
                option.value = v;
                // "Custom" comes from changing single values
                option.disabled = v === 'custom';
                return option;
            }));
        }
        input.value = value;
        input.disabled = !editable;
        row.classList.toggle('off', !editable);
    }
    $('difficulty-save').hidden = !editable;
    $('difficulty-save').disabled = !(draft || !character.difficulty);

    const parts = [make('h3', '', character.name), divider()];
    if (lives[character.life]) parts.push(make('p', 'needs', lives[character.life]));
    parts.push(make('p', '', `Last played by ${character.lastPlayedBy || 'nobody'}, ${day(character.lastPlayed)}`));
    if (!character.difficulty) parts.push(make('p', 'needs', 'No difficulty yet. Asked for when it is picked next.'));
    if (editable) parts.push(make('p', '', 'In a boss fight a change counts after the fight.'));
    $('character-details').replaceChildren(...parts);
}

async function loadWorlds() {
    const { status, data } = await request('/api/worlds');
    if (status !== 200) return;
    const json = JSON.stringify(data);
    if (json === shownWorlds) return;
    shownWorlds = json;
    if (data.playing) showCharacters(data);

    $('no-world').hidden = data.playing;
    $('world-content').hidden = !data.playing;
    if (!data.playing) return;

    const rename = async (path, ids, name, what) => {
        const next = await ask({ title: 'Rename ' + what, text: `What should ${name} be called?`, label: 'New name', value: name, ok: 'Rename' });
        if (next !== null) change(path, { ...ids, action: 'rename', name: next });
    };
    const remove = async (path, ids, name, what, text) => {
        const typed = await ask({
            title: 'Delete ' + what, text, label: `To make sure, type the name: ${name}`, match: name, ok: 'Delete', danger: true
        });
        if (typed !== null) change(path, { ...ids, action: 'delete', confirm: typed });
    };

    const characters = data.characters.map(c => {
        const ids = { id: c.id };
        const played = `${(c.playTime / 3600).toFixed(1)} hours`;
        const complete = `${Math.round(c.completion)}% complete`;
        const dead = lives[c.life];
        return {
            key: 'c' + c.id, name: c.name,
            kind: dead || (c.inUse ? 'Playing now' : 'Character'), colour: dead ? 'red' : c.inUse ? 'green' : '',
            line: `${played} · ${complete}`,
            lines: [`Last played by ${c.lastPlayedBy || 'nobody'}, ${day(c.lastPlayed)}`, `${played}, ${complete}`,
                c.preset ? 'Difficulty: ' + c.preset : ''].filter(Boolean),
            actions: [
                action('Rename', c.name, 'cr' + c.id, () => rename('/api/character', ids, c.name, 'character'), '', c.inUse),
                action('Delete', c.name, 'cd' + c.id, () => remove('/api/character', ids, c.name, 'character',
                    'The character is gone for good. There is no way to get it back.'), 'danger', c.inUse)
            ]
        };
    });

    const worlds = data.worlds.map(w => {
        const ids = { folder: w.folder };
        const lines = [
            w.runOver ? `${w.mode}. The run is over.` : w.mode,
            `Act ${w.act}, last played ${day(w.lastPlayed)}`,
            w.characters.length ? 'Characters: ' + w.characters.join(', ') : 'No characters',
            'Folder: ' + w.folder
        ];
        if (w.damaged) lines.push('The save was damaged, so this is from a backup.');
        return {
            key: 'w' + w.folder, name: w.name, emblem: 'e-world',
            kind: w.damaged ? 'Damaged: from a backup' : w.open ? 'Being played' : w.inUse ? 'In use' : 'World',
            colour: w.damaged ? 'red' : w.open || w.inUse ? 'green' : '',
            line: `${w.mode === 'Standard' ? '' : w.mode + ' · '}Act ${w.act} · ${day(w.lastPlayed)}`,
            lines,
            actions: [
                action('Rename', w.name, 'wr' + w.folder, () => rename('/api/world', ids, w.name, 'world'), '', w.inUse),
                action('Delete', w.name, 'wd' + w.folder, () => remove('/api/world', ids, w.name, 'world',
                    'The world goes to the folder of deleted worlds. You can move it back by hand.'), 'danger', w.inUse)
            ]
        };
    });
    for (const folder of data.unreadable) {
        worlds.push({
            key: 'u' + folder, name: folder, emblem: 'e-world', kind: 'Can\'t be read', colour: 'red',
            lines: ['The save of this world can\'t be read.'], actions: []
        });
    }
    worldLists.fill([$('characters'), characters, 'Nobody has made a character in this world yet.'], [$('worlds'), worlds, 'There are no worlds yet.']);
}

/* Sections, login */

// Every tab in the page is a section; what it needs when it is opened stands here
const tabs = [...document.querySelectorAll('[role="tab"]')];
// Loaded anew when it is opened, also if nothing changed meanwhile
const opened = { world: loadWorlds, characters: () => { shownWorlds = ''; loadWorlds(); }, map: openMap };
const openTabs = () => tabs.filter(element => !element.hidden);

function select(name) {
    tab = name;
    for (const element of tabs) {
        const selected = element.id === 'tab-' + name;
        element.setAttribute('aria-selected', String(selected));
        element.tabIndex = selected ? 0 : -1;
        $(element.getAttribute('aria-controls')).hidden = !selected;
        if (selected) $('page-name').textContent = element.textContent.trim();
    }
    if (csrf) opened[name]?.();
}

tabs.forEach(element => {
    element.addEventListener('click', () => select(element.id.slice(4)));
    element.addEventListener('keydown', event => {
        const tabs = openTabs(), index = tabs.indexOf(element);
        const step = { ArrowLeft: -1, ArrowRight: 1 }[event.key];
        const next = step ? (index + step + tabs.length) % tabs.length
            : event.key === 'Home' ? 0 : event.key === 'End' ? tabs.length - 1 : -1;
        if (next < 0) return;
        event.preventDefault();
        tabs[next].focus();
        select(tabs[next].id.slice(4));
    });
});

for (const [id, step] of [['previous', -1], ['next', 1]]) {
    $(id).addEventListener('click', () => {
        const tabs = openTabs();
        const now = tabs.findIndex(element => element.id === 'tab-' + tab);
        select(tabs[(now + step + tabs.length) % tabs.length].id.slice(4));
    });
}

$('login-form').addEventListener('submit', async event => {
    event.preventDefault();
    const submit = event.target.querySelector('button');
    submit.disabled = true;
    const { status, data } = await request('/api/login', { password: $('password').value });
    submit.disabled = false;
    $('login-error').textContent = status === 200 ? '' : data.message || 'That did not work.';
    if (status !== 200) return $('password').select();
    $('password').value = '';
    shownPlayers = shownWorlds = '';
    await refresh();
    if (!usesPad()) $('tab-' + tab).focus();
});

// Enter in the field means the action, not the first button
$('ask-input').addEventListener('keydown', event => {
    if (event.key !== 'Enter') return;
    event.preventDefault();
    if (!$('ask-ok').disabled) $('ask-ok').click();
});

$('logout').addEventListener('click', async () => {
    await request('/api/logout', {});
    showLogin('');
});

$('difficulty-save').addEventListener('click', () => {
    const character = chosenCharacter();
    if (!character) return;
    change('/api/difficulty', { id: character.id, ...shownValues(character) });
});

$('reset-all').addEventListener('click', async () => {
    const yes = await ask({
        title: 'Reset all', text: 'Set everything back to normal? This changes right away for everyone playing.'
            + ([...rows.values()].some(e => isLocked(e.setting)) ? ' What was set with the world stays.' : ''),
        ok: 'Reset all', danger: true
    });
    if (yes !== null) change('/api/settings/reset', {});
});

document.querySelectorAll('button.word').forEach(dress);
select('settings');
refresh();
