// Turns Web Push on for this browser, and keeps it linked to whoever is signed in.
const supported = 'serviceWorker' in navigator && 'PushManager' in window && 'Notification' in window;
const signedIn = () => !!document.querySelector('form[action="Account/Logout"]');

async function currentSubscription() {
    const worker = supported && await navigator.serviceWorker.getRegistration();
    return worker ? worker.pushManager.getSubscription() : null;
}

async function save(subscription) {
    const { endpoint, keys } = subscription.toJSON();
    const response = await fetch('push/subscribe', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ endpoint, p256dh: keys.p256dh, auth: keys.auth })
    });
    if (response.status !== 204) throw new Error(`The subscription was not saved (${response.status}).`);
}

function show(state) {
    for (const part of document.querySelectorAll('[data-push-state]'))
        part.hidden = part.dataset.pushState !== state && !(state === 'failed' && part.dataset.pushState === 'off');
}

async function refresh() {
    if (!document.querySelector('[data-push-key]')) return;
    if (!supported) return show('unsupported');
    if (Notification.permission === 'denied') return show('denied');
    show(await currentSubscription() ? 'on' : 'off');
}

async function turnOn(key) {
    // Must come first: browsers only ask for permission straight after a click.
    if (await Notification.requestPermission() !== 'granted') return refresh();
    show('busy');
    await navigator.serviceWorker.register('sw.js');
    const { pushManager } = await navigator.serviceWorker.ready;
    const options = { userVisibleOnly: true, applicationServerKey: key };
    let subscription;
    try {
        subscription = await pushManager.subscribe(options);
    } catch (error) {
        // An older subscription made with other keys has to go first.
        const old = await pushManager.getSubscription();
        if (!old) throw error;
        await old.unsubscribe();
        subscription = await pushManager.subscribe(options);
    }
    try {
        await save(subscription);
    } catch (error) {
        await subscription.unsubscribe();
        throw error;
    }
    await refresh();
}

document.addEventListener('click', event => {
    const button = event.target.closest('button[data-push-state="off"]');
    if (button) turnOn(button.closest('[data-push-key]').dataset.pushKey)
        .catch(error => { console.error(error); show('failed'); });
});

// After signing out, this browser must not show the previous person's notifications.
document.addEventListener('submit', event => {
    const form = event.target;
    if (form.getAttribute('action') !== 'Account/Logout' || !supported) return;
    event.preventDefault();
    const off = currentSubscription().then(subscription => subscription?.unsubscribe()).catch(console.error);
    Promise.race([off, new Promise(done => setTimeout(done, 1500))]).then(() => form.submit());
});

Blazor.addEventListener('enhancedload', refresh);
refresh();
if (signedIn()) currentSubscription().then(subscription => subscription && save(subscription)).catch(console.error);
