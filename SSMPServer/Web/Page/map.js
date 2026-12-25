'use strict';

// The map section. The picture comes tile by tile from the site that has it, straight into this browser and only while
// the section is open; the server says where it is and where on it the players are.
// Loaded before app.js, whose helpers are only used once the section is opened.

let theMap = null;
let mapState = null;

// New state of the server; app.js calls this every two seconds
function showMap(state) {
    mapState = state;
    if (tab === 'map') openMap();
}

function openMap() {
    if (!mapState?.map) return;
    theMap ??= new SketchMap(mapState.map);
    theMap.update(mapState.players);
}

class SketchMap {
    // Light enough for the dark map and apart from each other; the next player gets the next one
    static colours = ['#ffc857', '#6fd3ff', '#ff8f7a', '#9be37d', '#d6a4ff', '#ffb3d9', '#5fe3c4', '#e9e36a', '#a9b8ff', '#ffb27a'];
    static most = 4;            // pixels to a unit when nearest
    static near = 2;            // at least, when one player is followed

    constructor(picture) {
        this.picture = picture;
        this.stage = $('map-stage');
        this.layers = make('div', 'map-tiles');
        this.threads = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
        this.threads.setAttribute('class', 'map-threads');
        this.threads.setAttribute('aria-hidden', 'true');
        this.pins = make('div', 'map-pins');
        this.stage.append(this.layers, this.threads, this.pins);
        this.tiles = new Map();         // address -> image
        this.players = [];
        this.elements = new Map();      // id of a player -> pin
        this.x = picture.width / 2;     // what is in the middle, in units of the picture
        this.y = picture.height / 2;
        this.scale = 0;                 // pixels to a unit; 0 until the stage has a size
        this.free = false;              // the visitor moved the map: it no longer goes to the players by itself
        this.followed = null;
        this.loaded = 0;
        this.failed = false;
        this.tools();
        this.listen();
        this.credit();
    }

    tools() {
        const tool = (text, label, act, className) => {
            const element = button(text, act, className, label);
            element.title = label;
            return element;
        };
        $('map-tools').append(
            tool('−', 'Zoom out', () => this.zoomBy(1 / 1.5), 'sign'), tool('+', 'Zoom in', () => this.zoomBy(1.5), 'sign'),
            tool('All players', 'Show all players', () => this.showAll())
        );
    }

    credit() {
        const link = make('a', '', this.picture.site);
        link.href = this.picture.page;
        link.target = '_blank';
        link.rel = 'noopener noreferrer';
        $('map-credit').append('Sketch map from ', link, ', artwork by Team Cherry');
    }

    listen() {
        const stage = this.stage;
        const held = new Map();     // fingers or the mouse button -> [x, y]
        const spread = () => {
            const [a, b] = [...held.values()];
            return { x: (a[0] + b[0]) / 2, y: (a[1] + b[1]) / 2, far: Math.max(10, Math.hypot(a[0] - b[0], a[1] - b[1])) };
        };
        const take = event => {
            stage.setPointerCapture(event.pointerId);
            stage.classList.add('held');
        };
        stage.addEventListener('pointerdown', event => {
            if (event.button !== 0 || held.size === 2) return;
            held.set(event.pointerId, [event.clientX, event.clientY]);
            // On a pin it may become a press
            if (!event.target.closest('.pin')) take(event);
        });
        stage.addEventListener('pointermove', event => {
            const last = held.get(event.pointerId);
            if (!last) return;
            if (!stage.hasPointerCapture(event.pointerId)) {
                if (Math.hypot(event.clientX - last[0], event.clientY - last[1]) < 6) return;
                take(event);
            }
            const before = held.size === 2 && spread();
            held.set(event.pointerId, [event.clientX, event.clientY]);
            if (before) {
                const now = spread(), box = stage.getBoundingClientRect();
                this.pan(before.x - now.x, before.y - now.y);
                this.zoomBy(now.far / before.far, now.x - box.left, now.y - box.top);
            } else this.pan(last[0] - event.clientX, last[1] - event.clientY);
        });
        for (const end of ['pointerup', 'pointercancel', 'pointerleave']) {
            stage.addEventListener(end, event => {
                held.delete(event.pointerId);
                if (held.size === 0) stage.classList.remove('held');
            });
        }
        stage.addEventListener('wheel', event => {
            event.preventDefault();
            const box = stage.getBoundingClientRect();
            const lines = event.deltaMode === 0 ? event.deltaY : event.deltaY * 33;
            this.zoomBy(Math.exp(-Math.max(-150, Math.min(150, lines)) / 350), event.clientX - box.left, event.clientY - box.top);
        }, { passive: false });
        stage.addEventListener('dblclick', event => {
            const box = stage.getBoundingClientRect();
            if (!event.target.closest('.pin')) this.zoomBy(2, event.clientX - box.left, event.clientY - box.top);
        });
        stage.addEventListener('keydown', event => {
            if (event.ctrlKey || event.metaKey || event.altKey) return;
            const step = { ArrowLeft: [-80, 0], ArrowRight: [80, 0], ArrowUp: [0, -80], ArrowDown: [0, 80] }[event.key];
            if (step) this.pan(...step);
            else if (event.key === '+' || event.key === '=') this.zoomBy(1.4);
            else if (event.key === '-') this.zoomBy(1 / 1.4);
            else if (event.key === '0' || event.key === 'Home') this.showAll();
            else if (event.key === 'Escape' && this.followed !== null) this.follow(null);
            else return;
            event.preventDefault();
        });
        new ResizeObserver(() => this.resized()).observe(stage);
    }

    resized() {
        this.width = this.stage.clientWidth;
        this.height = this.stage.clientHeight;
        if (!this.width || !this.height) return;
        this.least = Math.min(this.width / this.picture.width, this.height / this.picture.height);
        if (this.free) this.draw();
        else this.goToPlayers();
    }

    /* Players */

    update(players) {
        this.players = players;
        if (this.followed !== null && !players.some(p => p.id === this.followed)) this.followed = null;
        this.list();
        if (!this.scale) return;            // the stage has no size yet: resized() goes on
        this.stage.classList.add('moving');
        clearTimeout(this.still);
        this.still = setTimeout(() => this.stage.classList.remove('moving'), 700);
        if (this.free) this.draw();
        else this.goToPlayers();
    }

    colour(player) {
        return SketchMap.colours[player.id % SketchMap.colours.length];
    }

    // The one who is followed, or all of them
    goToPlayers() {
        const followed = this.players.find(p => p.id === this.followed);
        if (followed) {
            if (followed.x === null) return this.draw();
            [this.x, this.y] = [followed.x, followed.y];
            this.scale = Math.max(this.scale, SketchMap.near);
            return this.draw();
        }
        const there = this.players.filter(p => p.x !== null);
        const xs = there.map(p => p.x), ys = there.map(p => p.y);
        if (there.length === 0) {
            [this.x, this.y, this.scale] = [this.picture.width / 2, this.picture.height / 2, this.least];
        } else {
            const [left, right, top, bottom] = [Math.min(...xs), Math.max(...xs), Math.min(...ys), Math.max(...ys)];
            [this.x, this.y] = [(left + right) / 2, (top + bottom) / 2];
            // Room at the edges for the names
            const room = Math.min((this.width - Math.min(260, this.width / 2)) / (right - left || 1),
                (this.height - 130) / (bottom - top || 1));
            this.scale = Math.min(1.6, Math.max(this.least, room));
        }
        this.draw();
    }

    showAll() {
        this.free = false;
        this.follow(null);
    }

    follow(id) {
        this.followed = id;
        if (id !== null) this.free = false;
        this.list();
        this.free ? this.draw() : this.goToPlayers();
    }

    followNext() {
        const there = this.players.filter(p => p.x !== null);
        if (there.length) this.follow(there[(there.findIndex(p => p.id === this.followed) + 1) % there.length].id);
    }

    pan(right, down) {
        if (!this.scale) return;
        this.release();
        this.x += right / this.scale;
        this.y += down / this.scale;
        this.draw();
    }

    // The place under the pointer stays under it; one who is followed stays in the middle
    zoomBy(factor, atX = this.width / 2, atY = this.height / 2) {
        if (!this.scale) return;
        const scale = Math.min(SketchMap.most, Math.max(this.least, this.scale * factor));
        if (this.followed !== null) {
            if (scale < SketchMap.near) this.release();
        } else {
            this.free = true;
            this.x += (atX - this.width / 2) * (1 / this.scale - 1 / scale);
            this.y += (atY - this.height / 2) * (1 / this.scale - 1 / scale);
        }
        this.scale = scale;
        this.draw();
    }

    release() {
        this.free = true;
        if (this.followed === null) return;
        this.followed = null;
        this.list();
    }

    /* Drawing */

    draw() {
        if (!this.scale || !this.width) return;
        this.x = Math.min(this.picture.width, Math.max(0, this.x));
        this.y = Math.min(this.picture.height, Math.max(0, this.y));
        this.left = this.x - this.width / 2 / this.scale;
        this.top = this.y - this.height / 2 / this.scale;
        if (this.failed) return;
        this.placeTiles();
        this.placePins();
        // Only what is looked at for a moment is loaded, not all that is passed on the way
        clearTimeout(this.wait);
        this.wait = setTimeout(() => this.load(), this.tiles.size ? 180 : 0);
    }

    // The coarsest level that is still sharp enough
    level() {
        const { finest, coarsest, tile } = this.picture;
        const wanted = this.scale * Math.min(2, devicePixelRatio || 1) * .7;
        let level = finest;
        while (level < coarsest && 1024 / (tile * 2 ** (level + 1 - finest)) >= wanted) level++;
        return level;
    }

    load() {
        if (tab !== 'map' || this.failed) return;
        const { tiles, tile, finest, coarsest, width, height } = this.picture;
        let level = this.level(), wanted;
        do {
            const size = tile * 2 ** (level - finest);
            wanted = [];
            const from = v => Math.max(0, Math.floor(v / size));
            const to = (v, end) => Math.min(Math.ceil(end / size), Math.ceil(v / size));
            for (let y = from(this.top); y < to(this.top + this.height / this.scale, height); y++) {
                for (let x = from(this.left); x < to(this.left + this.width / this.scale, width); x++) wanted.push([x, y]);
            }
            wanted = wanted.map(([x, y]) => ({ x: x * size, y: y * size, size, level,
                address: tiles.replace('{z}', level).replace('{x}', x).replace('{y}', y) }));
        } while (wanted.length > 24 && ++level <= coarsest);
        this.wanted = new Set(wanted.map(t => t.address));
        for (const one of wanted) if (!this.tiles.has(one.address)) this.fetch(one);
        this.tidy();
        this.placeTiles();
    }

    fetch(one) {
        const image = new Image();
        image.alt = '';
        image.draggable = false;
        image.decoding = 'async';
        image.referrerPolicy = 'no-referrer';
        const tile = { ...one, image, there: false, broken: false };
        this.tiles.set(one.address, tile);
        image.addEventListener('load', () => {
            tile.there = true;
            image.classList.add('there');
            this.loaded++;
            clearTimeout(this.patience);
            this.tidy();
        });
        image.addEventListener('error', () => {
            tile.broken = true;
            image.remove();
            if (!this.loaded && [...this.tiles.values()].every(t => t.broken)) this.fail();
        });
        if (!this.loaded) {
            clearTimeout(this.patience);
            this.patience = setTimeout(() => this.loaded || this.fail(), 15000);
        }
        image.src = one.address;
        // The finer ones over the coarser ones
        const next = [...this.layers.children].find(other => Number(other.dataset.level) < one.level);
        image.dataset.level = one.level;
        this.layers.insertBefore(image, next || null);
    }

    // Tiles of another level go once the wanted ones are there; the browser keeps them for the next time
    tidy() {
        if (!this.wanted || ![...this.wanted].every(a => this.tiles.get(a)?.there || this.tiles.get(a)?.broken)) return;
        for (const [address, tile] of this.tiles) {
            if (this.wanted.has(address)) continue;
            tile.image.remove();
            this.tiles.delete(address);
        }
    }

    placeTiles() {
        for (const { image, x, y, size } of this.tiles.values()) {
            image.style.transform = `translate(${(x - this.left) * this.scale}px, ${(y - this.top) * this.scale}px) scale(${size * this.scale / 1024})`;
        }
    }

    fail() {
        this.failed = true;
        clearTimeout(this.patience);
        this.stage.hidden = $('map-tools').hidden = true;
        const box = $('map-failed');
        box.replaceChildren(
            make('p', '', `The map cannot be loaded from ${this.picture.site} right now. The list still says where everybody is.`),
            button('Try again', () => this.retry(), 'word')
        );
        box.hidden = false;
        this.list();
    }

    retry() {
        for (const { image } of this.tiles.values()) image.remove();
        this.tiles.clear();
        this.failed = false;
        $('map-failed').hidden = true;
        this.stage.hidden = $('map-tools').hidden = false;
        this.list();
        this.resized();
        this.stage.focus();
    }

    // Pins that would lie over each other are fanned out beside the middle of their places, each on a thread
    placePins() {
        const seen = new Set();
        let groups = [];
        for (const player of this.players) {
            if (player.x === null) continue;
            seen.add(player.id);
            const element = this.pin(player);
            groups.push(this.arrange([{ player, wide: element.offsetWidth, high: element.offsetHeight,
                x: (player.x - this.left) * this.scale, y: (player.y - this.top) * this.scale }]));
        }
        for (const [id, element] of this.elements) {
            if (seen.has(id)) continue;
            element.remove();
            this.elements.delete(id);
        }

        const over = (a, b) => a.left < b.right && b.left < a.right && a.top < b.bottom && b.top < a.bottom;
        for (let i = 0; i < groups.length; i++) {
            const other = groups.findIndex((group, k) => k > i && over(groups[i], group));
            if (other < 0) continue;
            const both = this.arrange([...groups[i].pins, ...groups[other].pins]);
            groups = [both, ...groups.filter((_, k) => k !== i && k !== other)];
            i = -1;
        }

        const space = 'http://www.w3.org/2000/svg';
        const draw = (name, values) => {
            const element = document.createElementNS(space, name);
            for (const [key, value] of Object.entries(values)) element.setAttribute(key, value);
            return element;
        };
        const threads = [];
        for (const { pins, places } of groups) {
            pins.forEach((pin, index) => {
                const { x, y, left } = places[index];
                const element = this.elements.get(pin.player.id);
                element.classList.toggle('left', left);
                // To the left the pin ends at its place
                element.style.transform = `translate(${x}px, ${y}px)` + (left ? ' translateX(-100%) translateX(.95rem)' : '');
                if (pins.length === 1) return;
                threads.push(draw('line', { x1: pin.x, y1: pin.y, x2: x, y2: y }), draw('circle', { cx: pin.x, cy: pin.y, r: 2.5 }));
            });
        }
        this.threads.replaceChildren(...threads);
    }

    // Where the pins of a group go, and the box they fill together
    arrange(pins) {
        const { high } = pins[0], half = high / 2;
        if (pins.length === 1) {
            const [{ x, y, wide }] = pins;
            // The name on the other side where it would be cut off
            const left = x - half + wide > this.width && x < this.width + half && x > wide;
            const from = left ? x + half - wide : x - half;
            return { pins, places: [{ x, y, left }], left: from, right: from + wide, top: y - half, bottom: y + half };
        }

        pins.sort((a, b) => a.x - b.x || a.player.id - b.player.id);
        const rows = Math.ceil(pins.length / 2), aside = high * .9;
        const wide = side => Math.max(...side.map(pin => pin.wide)) + aside - half;
        const before = wide(pins.slice(0, rows)), after = wide(pins.slice(rows)), tall = rows * half;
        const middle = key => pins.reduce((sum, pin) => sum + pin[key], 0) / pins.length;
        const within = (v, from, to) => from > to ? (from + to) / 2 : Math.min(to, Math.max(from, v));
        let x = middle('x'), y = middle('y');
        // Not over the edge, if the place itself is to be seen
        if (x > 0 && x < this.width && y > 0 && y < this.height) {
            x = within(x, before, this.width - after);
            y = within(y, tall, this.height - tall);
        }
        const places = pins.map((_, index) => {
            const left = index < rows;
            const [place, count] = left ? [index, rows] : [index - rows, pins.length - rows];
            return { x: x + (left ? -aside : aside), y: y + (place - (count - 1) / 2) * high, left };
        });
        return { pins, places, left: x - before, right: x + after, top: y - tall, bottom: y + tall };
    }

    pin(player) {
        let pin = this.elements.get(player.id);
        if (!pin) {
            pin = button('', () => this.follow(this.followed === player.id ? null : player.id), 'pin');
            // The list has the same for the keyboard
            pin.tabIndex = -1;
            pin.append(ink('e-one', 40, 40), make('span'));
            this.elements.set(player.id, pin);
            this.pins.append(pin);
        }
        pin.style.setProperty('--player', this.colour(player));
        pin.lastChild.textContent = player.name;
        pin.title = player.at === 'last' ? `${player.name} was here last` : `${player.name}, ${player.area}`;
        pin.setAttribute('aria-label', pin.title);
        pin.classList.toggle('last', player.at === 'last');
        pin.classList.toggle('chosen', player.id === this.followed);
        return pin;
    }

    /* The list beside the map */

    list() {
        const time = seconds => seconds < 60 ? 'just arrived' : seconds < 3600 ? `for ${Math.floor(seconds / 60)} min`
            : `for ${Math.floor(seconds / 3600)} h ${Math.floor(seconds % 3600 / 60)} min`;
        const rows = this.players.map(player => ({
            player,
            where: player.area ? `${player.area}, ${time(player.seconds)}` : 'Not in the game yet',
            note: !player.area || player.at === 'here' ? ''
                : player.at === 'undrawn' ? 'This place is not on the map'
                : player.x !== null ? 'Not on the map; shown where they were last' : 'Exact place not known'
        }));
        const json = JSON.stringify([rows.map(r => [r.player.id, r.player.name, r.player.scene, r.where, r.note]), this.followed, this.failed]);
        if (json === this.listed) return;
        this.listed = json;

        const box = $('map-players');
        const focused = box.contains(document.activeElement) ? document.activeElement.dataset.key : null;
        const entries = rows.map(({ player, where, note }) => {
            const place = !this.failed && player.x !== null;
            const element = button('', () => {
                if (!place) return;
                this.follow(this.followed === player.id ? null : player.id);
                // On a phone the list goes on below the map
                this.stage.scrollIntoView({ block: 'nearest' });
            }, 'traveller');
            const text = make('span');
            const lines = [['title', player.name], ['sub', where], ['sub', note]].filter(line => line[1]);
            text.append(...lines.map(([className, line]) => {
                const part = make('span', className, line);
                part.style.display = 'block';
                return part;
            }));
            element.append(ink('e-one', 40, 40), text);
            element.style.setProperty('--player', this.colour(player));
            element.dataset.key = player.id;
            element.title = [place && (this.followed === player.id ? 'Stop following' : 'Follow'), player.scene && 'Room: ' + player.scene]
                .filter(Boolean).join(' · ');
            if (place) element.setAttribute('aria-pressed', String(this.followed === player.id));
            else element.setAttribute('aria-disabled', 'true');
            return element;
        });
        box.replaceChildren(make('h3', '', 'Players'), divider(),
            ...entries.length ? entries : [make('p', 'empty', 'Nobody is online.')]);
        if (focused !== null) entries.find(e => e.dataset.key === focused)?.focus();
    }
}

// With a controller: sticks and cross move the map, the triggers zoom, buttons go from player to player (see pad.js)
{
    const steps = { left: [-1, 0], right: [1, 0], up: [0, -1], down: [0, 1] };
    let step = null;
    addEventListener('DOMContentLoaded', () => {
        controllers.map = {
            hints: () => theMap?.failed ? [['pad-down', 'Try again']] : [['pad-stick', 'Move the map'],
                ['pad-triggers', 'Zoom'], ['pad-down', 'Next player'], ['pad-up', 'All players']],
            press(button) {
                if (!theMap) return false;
                if (theMap.failed) {
                    if (button === 'a') theMap.retry();
                } else if (button === 'a') theMap.followNext();
                else if (button === 'y') theMap.showAll();
                // The stick comes as a direction too, but moves smoothly by itself
                else if (steps[button]) step = steps[button];
                return button === 'a' || button === 'y' || button in steps;
            },
            frame({ x, y, rx, ry, lt, rt, seconds }) {
                const [right, down] = [x || rx, y || ry];
                if (!theMap || theMap.failed) step = null;
                else if (right || down) theMap.pan(right * 750 * seconds, down * 750 * seconds);
                else if (step) theMap.pan(step[0] * 80, step[1] * 80);
                step = null;
                if (theMap && !theMap.failed && rt !== lt) theMap.zoomBy(Math.exp((rt - lt) * 1.8 * seconds));
            }
        };
    });
}
