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

function make(tag, className, text) {
    const element = document.createElement(tag);
    if (className) element.className = className;
    if (text !== undefined) element.textContent = text;
    return element;
}

function button(text, onClick, className, label) {
    const element = make('button', className, text);
    element.type = 'button';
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
        return { status: 0, data: { message: 'The server does not answer.' } };
    }
    let data = {};
    try { data = await response.json(); } catch { /* not ours */ }
    return { status: response.status, data };
}

// One after the other, so that the last press wins
function change(path, body, quiet) {
    pending++;
    changes++;
    queue = queue.then(async () => {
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

function showLogin(message) {
    clearTimeout(timer);
    csrf = '';
    $('app').hidden = true;
    $('login').hidden = false;
    $('status').textContent = '';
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
        if (tab === 'world' && (shownWorlds === '' || ++polls % 5 === 0)) await loadWorlds();
    } else {
        $('status').textContent = data.message || 'The server does not answer.';
    }
    clearTimeout(timer);
    timer = setTimeout(refresh, 2000);
}

function show(state) {
    const count = state.players.length;
    $('status').textContent = `Version ${state.version} · ${state.world === null ? 'no world' : 'world ' + state.world}`
        + ` · ${count} ${count === 1 ? 'player' : 'players'} online`;
    $('warning').hidden = !state.diskError;
    $('warning').textContent = state.diskError ? `The world is NOT being saved: ${state.diskError}` : '';
    if (rows.size === 0) buildSettings(state.settings);
    for (const setting of state.settings) updateRow(setting);
    showPlayers(state.players);
}

/* Settings */

function buildSettings(settings) {
    const groups = new Map();
    for (const setting of settings) {
        let group = groups.get(setting.group);
        if (!group) {
            const id = 'group-' + groups.size;
            group = make('div', 'frame');
            group.id = id;
            group.tabIndex = -1;
            group.append(make('h2', '', setting.group), document.querySelector('.divider').cloneNode(true));
            groups.set(setting.group, group);
            $('groups').append(group);
            const link = make('a', '', setting.group);
            link.href = '#' + id;
            $('jump').append(link);
        }
        group.append(buildRow(setting));
    }
}

function buildRow(setting) {
    const id = 'set-' + setting.id;
    const row = make('div', 'row');
    const text = make('div', 'text');
    const name = make('label', 'name', setting.name);
    name.htmlFor = id;
    const help = make('p', '', setting.help);
    help.id = id + '-help';
    const shownDefault = setting.isSwitch ? (setting.def === 'true' ? 'on' : 'off')
        : setting.choices ? setting.choices[Number(setting.def)] : setting.def;
    const def = make('p', '', 'Default: ' + shownDefault);
    def.id = id + '-default';
    const needs = make('p', 'needs');
    needs.id = id + '-needs';
    text.append(name, help, def, needs);

    const entry = { setting, row, needs, dirty: false };
    const control = make('div', 'control');
    const send = value => {
        entry.dirty = false;
        entry.setting.value = String(value);
        mark(entry);
        change('/api/setting', { id: setting.id, value: String(value) }, true);
    };

    let input;
    if (setting.isSwitch) {
        const holder = make('label', 'switch');
        input = make('input');
        input.type = 'checkbox';
        input.setAttribute('role', 'switch');
        const word = make('span');
        word.setAttribute('aria-hidden', 'true');
        holder.append(input, word);
        control.append(holder);
        entry.word = word;
        input.addEventListener('change', () => send(input.checked));
    } else if (setting.choices) {
        input = make('select');
        setting.choices.forEach((choice, index) => {
            const option = make('option', '', choice);
            option.value = String(index);
            input.append(option);
        });
        control.append(input);
        input.addEventListener('change', () => send(input.value));
    } else {
        const stepper = make('div', 'stepper');
        input = make('input');
        input.type = 'number';
        input.min = setting.min;
        input.max = setting.max;
        input.step = setting.step;
        input.inputMode = setting.step < 1 ? 'decimal' : 'numeric';
        const press = direction => {
            if (input.disabled) return;
            const now = Number(entry.setting.value);
            const next = Math.min(setting.max, Math.max(setting.min, now + direction * setting.step));
            const rounded = Math.round(next * 1000) / 1000;
            if (rounded === now) return;
            input.value = rounded;
            send(rounded);
        };
        entry.less = button('−', () => press(-1), '', 'Less: ' + setting.name);
        entry.more = button('+', () => press(1), '', 'More: ' + setting.name);
        stepper.append(entry.less, input, entry.more);
        control.append(stepper);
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

    input.id = id;
    input.setAttribute('aria-describedby', `${id}-help ${id}-default ${id}-needs`);
    entry.input = input;
    entry.reset = button('Reset', () => {
        input.focus();
        change('/api/setting/reset', { id: setting.id }, true);
    }, 'reset quiet', 'Reset ' + setting.name);
    row.append(text, control, entry.reset);
    rows.set(setting.id, entry);
    return row;
}

function updateRow(setting) {
    const entry = rows.get(setting.id);
    if (!entry) return;
    entry.setting = setting;
    if (!entry.dirty) {
        if (setting.isSwitch) entry.input.checked = setting.value === 'true';
        else if (entry.input.value !== setting.value) entry.input.value = setting.value;
    }
    mark(entry);
}

// Greyed without its parent; reset only where there is something to reset
function mark(entry) {
    const setting = entry.setting;
    const parent = setting.parent ? rows.get(setting.parent) : null;
    const off = !!parent && parent.setting.value !== 'true';
    entry.row.classList.toggle('off', off);
    entry.needs.textContent = off ? `Has an effect only with "${parent.setting.name}" on.` : '';
    entry.input.disabled = off;
    entry.reset.disabled = off || setting.value === setting.def;
    if (entry.word) entry.word.textContent = setting.value === 'true' ? 'On' : 'Off';
    if (entry.less) {
        entry.less.setAttribute('aria-disabled', String(off || Number(setting.value) <= setting.min));
        entry.more.setAttribute('aria-disabled', String(off || Number(setting.value) >= setting.max));
    }
    for (const other of rows.values()) {
        if (other.setting.parent === setting.id) mark(other);
    }
}

/* Questions */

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
    accept.textContent = ok;
    accept.className = danger ? 'danger' : 'primary';
    const check = () => accept.disabled = match !== undefined && input.value !== match;
    input.oninput = check;
    check();
    dialog.returnValue = 'cancel';
    dialog.showModal();
    if (label !== undefined) input.focus();
    return new Promise(resolve => dialog.addEventListener(
        'close', () => resolve(dialog.returnValue === 'ok' ? input.value : null), { once: true }
    ));
}

/* Lists */

// Rebuilt only on a change; the focus stays where it was
function fill(container, items, empty) {
    const key = container.contains(document.activeElement) ? document.activeElement.dataset.key : null;
    container.replaceChildren(...items);
    if (items.length === 0) container.append(make('p', 'small', empty));
    if (key) [...container.querySelectorAll('button')].find(b => b.dataset.key === key)?.focus();
}

function item(title, tags, lines, actions) {
    const element = make('div', 'item');
    const text = make('div');
    const heading = make('h3', '', title);
    for (const tag of tags) heading.append(make('span', 'tag', tag));
    text.append(heading, ...lines.map(line => make('p', '', line)));
    const buttons = make('div', 'actions');
    buttons.append(...actions);
    element.append(text, buttons);
    return element;
}

function action(text, name, key, onClick, className, disabled) {
    const element = button(text, onClick, className, `${text} ${name}`);
    element.dataset.key = key;
    element.disabled = !!disabled;
    return element;
}

function showPlayers(players) {
    const json = JSON.stringify(players);
    if (json === shownPlayers) return;
    shownPlayers = json;

    fill($('players'), players.map(player => {
        const act = (what, extra) => change('/api/player', { id: player.id, name: player.name, action: what }, extra);
        const confirmed = async (what, title, text) => {
            if (await ask({ title, text, ok: title, danger: true }) !== null) act(what);
        };
        const lines = [player.scene ? 'In ' + player.scene : 'Not in a room yet'];
        if (player.team !== 'None') lines.push('Team ' + player.team);
        return item(player.name, player.admin ? ['Admin'] : [], [lines.join(' · ')], [
            action(player.admin ? 'Remove admin' : 'Make admin', player.name, 'admin' + player.id,
                () => act(player.admin ? 'unadmin' : 'admin')),
            action('Kick', player.name, 'kick' + player.id,
                () => confirmed('kick', 'Kick', `Disconnect ${player.name}? They can join again.`)),
            action('Ban', player.name, 'ban' + player.id,
                () => confirmed('ban', 'Ban',
                    `Ban ${player.name}? They cannot join again until you type "unban" on the server's console.`),
                'danger')
        ]);
    }), 'Nobody is online.');
}

async function loadWorlds() {
    const { status, data } = await request('/api/worlds');
    if (status !== 200) return;
    const json = JSON.stringify(data);
    if (json === shownWorlds) return;
    shownWorlds = json;

    $('no-world').hidden = data.playing;
    $('world-content').hidden = !data.playing;
    if (!data.playing) return;

    const day = text => new Date(text).toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: 'numeric' });
    const rename = async (path, ids, name, what) => {
        const next = await ask({ title: 'Rename ' + what, text: `New name for ${name}.`, label: 'Name', value: name, ok: 'Rename' });
        if (next !== null) change(path, { ...ids, action: 'rename', name: next });
    };
    const remove = async (path, ids, name, what, text) => {
        const typed = await ask({
            title: 'Delete ' + what, text, label: `Type the name to confirm: ${name}`, match: name, ok: 'Delete', danger: true
        });
        if (typed !== null) change(path, { ...ids, action: 'delete', confirm: typed });
    };

    fill($('characters'), data.characters.map(c => {
        const ids = { id: c.id };
        const hours = (c.playTime / 3600).toFixed(1);
        return item(c.name, c.inUse ? ['Playing now'] : [], [
            `Last played by ${c.lastPlayedBy || 'nobody'}, ${day(c.lastPlayed)}`,
            `${hours} hours · ${Math.round(c.completion)}% complete`
        ], [
            action('Rename', c.name, 'cr' + c.id, () => rename('/api/character', ids, c.name, 'character'), '', c.inUse),
            action('Delete', c.name, 'cd' + c.id, () => remove('/api/character', ids, c.name, 'character',
                'This deletes the character for good.'), 'danger', c.inUse)
        ]);
    }), 'The world has no characters yet.');

    const worlds = data.worlds.map(w => {
        const ids = { folder: w.folder };
        const tags = w.open ? ['Being played'] : w.inUse ? ['In use'] : [];
        if (w.damaged) tags.push('Damaged: from a backup');
        return item(w.name, tags, [
            `Act ${w.act}, last played ${day(w.lastPlayed)} · folder ${w.folder}`,
            w.characters.length ? 'Characters: ' + w.characters.join(', ') : 'No characters'
        ], [
            action('Rename', w.name, 'wr' + w.folder, () => rename('/api/world', ids, w.name, 'world'), '', w.inUse),
            action('Delete', w.name, 'wd' + w.folder, () => remove('/api/world', ids, w.name, 'world',
                'The world is moved to the folder of deleted worlds. It can be moved back by hand.'), 'danger', w.inUse)
        ]);
    });
    for (const folder of data.unreadable) worlds.push(item(folder, ['Cannot be read'], [], []));
    fill($('worlds'), worlds, 'No worlds.');
}

/* Tabs, login */

const tabs = [...document.querySelectorAll('[role="tab"]')];

function select(name) {
    tab = name;
    for (const element of tabs) {
        const selected = element.id === 'tab-' + name;
        element.setAttribute('aria-selected', String(selected));
        element.tabIndex = selected ? 0 : -1;
        $(element.getAttribute('aria-controls')).hidden = !selected;
    }
    if (name === 'world' && csrf) loadWorlds();
}

tabs.forEach((element, index) => {
    element.addEventListener('click', () => select(element.id.slice(4)));
    element.addEventListener('keydown', event => {
        const step = { ArrowLeft: -1, ArrowRight: 1 }[event.key];
        const next = step ? (index + step + tabs.length) % tabs.length
            : event.key === 'Home' ? 0 : event.key === 'End' ? tabs.length - 1 : -1;
        if (next < 0) return;
        event.preventDefault();
        tabs[next].focus();
        select(tabs[next].id.slice(4));
    });
});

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
    $('tab-' + tab).focus();
});

$('logout').addEventListener('click', async () => {
    await request('/api/logout', {});
    showLogin('');
});

$('reset-all').addEventListener('click', async () => {
    const yes = await ask({
        title: 'Reset all', text: 'Set every setting back to its default? This applies at once, for everyone playing.',
        ok: 'Reset all', danger: true
    });
    if (yes !== null) change('/api/settings/reset', {});
});

select('settings');
refresh();
