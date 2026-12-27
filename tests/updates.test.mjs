import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';
import vm from 'node:vm';

function load() {
    const events = new Map();
    const storage = new Map();
    const fields = [];
    const register = (key, callback) => events.set(key, callback);
    const state = { checks: 0, reloads: 0, now: 0, blocked: false, changed: false };
    const context = {
        window: {
            addEventListener: register,
            setInterval: (callback, delay) => register(delay, callback),
            location: { reload: () => state.reloads++ }
        },
        navigator: { onLine: true },
        performance: { now: () => state.now },
        localStorage: { getItem: key => storage.get(key) ?? null },
        sessionStorage: { getItem: key => storage.get(key) ?? null, setItem: (key, value) => storage.set(key, value) },
        document: {
            visibilityState: 'visible',
            currentScript: { dataset: { build: '1234abcd' } },
            addEventListener: register,
            querySelector: () => state.blocked,
            querySelectorAll: () => fields
        }
    };
    vm.runInNewContext(readFileSync(new URL('../src/YALA/wwwroot/updates.js', import.meta.url), 'utf8'), context);
    const updates = context.window.yalaUpdates;
    updates.watch({
        async invokeMethodAsync(method, build) {
            state.checks++;
            state.build = build;
            if (state.check) await state.check();
            if (state.changed) updates.reloadIfSafe('abcd1234');
            return state.changed;
        }
    });
    return { context, events, storage, fields, state };
}

test('polls the original build on resume, serializes checks and recovers from a failed request', async () => {
    const { context, events, state } = load();
    await Promise.resolve();
    context.document.currentScript.dataset.build = 'abcd1234';
    context.document.visibilityState = 'hidden';
    await events.get(60000)();
    context.document.visibilityState = 'visible';
    context.navigator.onLine = false;
    await events.get('focus')();
    assert.equal(state.checks, 1);
    context.navigator.onLine = true;
    let reject;
    state.check = () => new Promise((_, fail) => reject = fail);
    const pending = events.get('online')();
    await events.get('focus')();
    assert.equal(state.checks, 2);
    reject(new Error('connection lost'));
    await pending;
    state.check = null;
    await events.get('visibilitychange')();
    assert.equal(state.checks, 3);
    assert.equal(state.build, '1234abcd');
    assert.equal(state.reloads, 0);
});

test('a draft started during a check, recent typing and dirty account fields defer the reload', async () => {
    const { events, fields, state } = load();
    await Promise.resolve();
    state.changed = true;
    state.check = () => state.blocked = true;
    await events.get(60000)();
    state.check = null;
    state.blocked = false;
    events.get('input')();
    await events.get(5000)();
    state.now += 3000;
    fields.push({ type: 'text', value: 'draft', defaultValue: '' });
    await events.get(5000)();
    assert.equal(state.reloads, 0);
    fields[0].value = '';
    await events.get(5000)();
    await events.get('focus')();
    assert.equal(state.reloads, 1);
});

test('all saved queues block reload until acknowledged or discarded, even if storage is damaged', async () => {
    const { context, events, storage, state } = load();
    await Promise.resolve();
    state.changed = true;
    for (const key of ['yala.pending-mutations.v2', 'yala.pending-mutations']) {
        for (const value of ['[{}]', '[{"sent":true}]', '[{"error":"retry"}]', 'null', '{broken']) {
            storage.set(key, value);
            await events.get('focus')();
            assert.equal(state.reloads, 0);
        }
        storage.set(key, '[]');
    }
    const saved = context.localStorage;
    context.localStorage = { getItem() { throw new Error('Storage blocked'); } };
    await events.get(5000)();
    assert.equal(state.reloads, 0);
    context.localStorage = saved;
    await events.get(5000)();
    assert.equal(state.reloads, 1);
});

test('a stale shell will not repeatedly reload for the same build', async () => {
    const { events, state, storage } = load();
    await Promise.resolve();
    state.changed = true;
    storage.set('yala.last-update', JSON.stringify({ build: 'abcd1234', time: Date.now() }));
    await events.get('pageshow')();
    assert.equal(state.reloads, 0);
});
