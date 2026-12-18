const DEFAULT_AREAS = [
    "Kitchenette",
    "Bathroom (Shared)",
    "Bedroom Floor",
    "Trash / Common",
    "Study Desks"
];

const STORAGE_ROOMS_KEY = "hatingkapatid_v20_rooms";
localStorage.removeItem("dormsync_v19_accounts");
localStorage.removeItem("dormsync_v19_rooms");
let antiforgeryToken = null;
let existingDormRooms = [];

let activeRoomId = null;
let currentUser = { name: '', short: '', email: '', bed: 'Bed 1', role: 'Room Admin' };
let selectedVerifyIdx = 0;
let uploadedDataUrl = [];
let evidenceGeneration = 0;
let evidenceRevision = 0;
let pendingPhotoChange = null;
let pendingRoomWrites = new Set();
let deletingChores = new Set();
let activeStream = null;
let countdownInterval = null;
let lastSeenNotifId = null;

async function refreshAntiforgeryToken() {
    const response = await fetch('/Account/AntiforgeryToken');
    if (!response.ok) {
        throw new Error('Unable to prepare a secure request. Reload the page and try again.');
    }

    const data = await response.json();
    antiforgeryToken = data.token;
}

async function postJson(url, body = {}) {
    if (!antiforgeryToken) {
        await refreshAntiforgeryToken();
    }

    return fetch(url, {
        method: 'POST',
        headers: {
            'Content-Type': 'application/json',
            'RequestVerificationToken': antiforgeryToken
        },
        body: JSON.stringify(body)
    });
}

async function responseMessage(response, fallback) {
    const data = await response.json().catch(() => ({}));
    return data.message || (data.errors && Object.values(data.errors).flat().join(" ")) || data.title || fallback;
}

async function syncWithServer() {
    try {
        const response = await fetch('/Dashboard/LoadState');
        if (response.status === 401) {
            existingDormRooms = [];
            localStorage.setItem(STORAGE_ROOMS_KEY, '[]');
            return false;
        }
        if (!response.ok) {
            throw new Error('Unable to load your dorm data.');
        }

        const data = await response.json();
        existingDormRooms = Array.isArray(data.rooms) ? data.rooms : [];
        // Server is the authoritative store; avoid browser quota limits for photos.
        const userRoom = existingDormRooms.find(room =>
            room.roommates.some(member => member.email && member.email.toLowerCase() === currentUser.email.toLowerCase())
        );
        if (userRoom) {
            const member = userRoom.roommates.find(item => item.email.toLowerCase() === currentUser.email.toLowerCase());
            currentUser.name = member.name; currentUser.short = member.short;
            currentUser.bed = member.bed;
            currentUser.role = member.role;
            activeRoomId = userRoom.id;
        }
        return true;
    } catch (error) {
        existingDormRooms = [];
        localStorage.setItem(STORAGE_ROOMS_KEY, '[]');
        showToast(error.message || 'Unable to load your dorm data.');
        return false;
    }
}

async function pushStateToServer() {
    try {
        const response = await postJson('/Dashboard/SaveState', { rooms: existingDormRooms });
        if (!response.ok) {
            showToast(await responseMessage(response, 'Your changes could not be saved.'));
        } else { localStorage.setItem(STORAGE_ROOMS_KEY, String(Date.now())); }
    } catch (error) {
        showToast(error.message || 'Your changes could not be saved.');
    }
}

window.addEventListener("storage", async (event) => {
    if (event.key === STORAGE_ROOMS_KEY && activeRoomId && event.newValue !== '[]') {
        await syncWithServer();
        const room = getActiveRoom();
        if (room && room.notifications.length > 0) {
            const latest = room.notifications[0];
            const myKey = currentUser.email || currentUser.name;
            if (latest.id !== lastSeenNotifId) {
                lastSeenNotifId = latest.id;
                if (latest.ringOnceForOthers && latest.actorKey !== myKey) {
                    const vTargetId = latest.targetVerificationId || latest.verificationId;
                    const vItem = vTargetId ? room.verificationQueue.find(v => v.id === vTargetId) : null;
                    const myBedKey = normalizeBedLabel(currentUser.bed).toLowerCase();
                    const isDoer = vItem && normalizeBedLabel(vItem.submitterBed).toLowerCase() === myBedKey;
                    const hasVoted = vItem && (
                        (Array.isArray(vItem.votedBeds) && vItem.votedBeds.includes(myBedKey)) ||
                        (Array.isArray(vItem.votedUserKeys) && vItem.votedUserKeys.includes(myKey.toLowerCase()))
                    );
                    if (!isDoer && !hasVoted) {
                        playSingleBellDing();
                    }
                }
            }
        }
        if (room) openMainAppForRoom(room);
        else renderAll();
    }
});

function getActiveRoom() {
    if (!activeRoomId) return null;
    return existingDormRooms.find(r => r.id === activeRoomId) || null;
}

function persistStorage() {
    // Server is the authoritative store; avoid browser quota limits for photos.
    const write = pushStateToServer();
    pendingRoomWrites.add(write);
    write.finally(() => pendingRoomWrites.delete(write));
}

/* ---------- Web Audio Bell Sound Engine ---------- */
let audioCtx = null;
let nonstopRingTimer = null;
let isBellRinging = false;
let alarmMutedUntil = 0;

function ensureAudioContext() {
    if (!audioCtx) {
        const Ctx = window.AudioContext || window.webkitAudioContext;
        if (Ctx) audioCtx = new Ctx();
    }
    if (audioCtx && audioCtx.state === 'suspended') {
        audioCtx.resume().catch(() => { });
    }
}

['click', 'keydown', 'touchstart'].forEach(evt => {
    document.addEventListener(evt, ensureAudioContext, { passive: true });
});

function playSingleBellDing() {
    try {
        ensureAudioContext();
        if (!audioCtx) return;
        const now = audioCtx.currentTime;
        const freqs = [987.77, 1480, 1975.5, 2960];
        freqs.forEach((freq, i) => {
            const osc = audioCtx.createOscillator();
            const gain = audioCtx.createGain();
            osc.type = i % 2 === 0 ? 'sine' : 'triangle';
            osc.frequency.setValueAtTime(freq, now);

            const peak = 0.28 / (i + 1);
            gain.gain.setValueAtTime(0.0001, now);
            gain.gain.exponentialRampToValueAtTime(peak, now + 0.01);
            gain.gain.exponentialRampToValueAtTime(0.0001, now + 0.9);

            osc.connect(gain);
            gain.connect(audioCtx.destination);
            osc.start(now);
            osc.stop(now + 0.95);
        });
    } catch (err) { }
}

let activeAlarmNodes = [];
let alarmMasterGain = null;

function playAnnoyingAlarmPulse() {
    try {
        ensureAudioContext();
        if (!audioCtx) return;
        const now = audioCtx.currentTime;
        const strikes = [0, 0.13, 0.26];
        strikes.forEach((offset) => {
            const t = now + offset;
            const clashFreqs = [1396.91, 1480.0, 2793.83, 3135.96, 3729.31];
            clashFreqs.forEach((freq, i) => {
                const osc = audioCtx.createOscillator();
                const gain = audioCtx.createGain();
                osc.type = i % 2 === 0 ? 'sawtooth' : 'square';
                osc.frequency.setValueAtTime(freq, t);
                osc.frequency.exponentialRampToValueAtTime(freq * 1.03, t + 0.11);

                const peak = 0.22 / (1 + i * 0.35);
                gain.gain.setValueAtTime(0.0001, t);
                gain.gain.exponentialRampToValueAtTime(peak, t + 0.005);
                gain.gain.exponentialRampToValueAtTime(0.0001, t + 0.115);

                if (!alarmMasterGain) {
                    alarmMasterGain = audioCtx.createGain();
                    alarmMasterGain.gain.setValueAtTime(1, audioCtx.currentTime);
                    alarmMasterGain.connect(audioCtx.destination);
                }
                osc.connect(gain);
                gain.connect(alarmMasterGain);
                osc.start(t);
                osc.stop(t + 0.12);
                activeAlarmNodes.push({ osc, gain });
                osc.onended = () => {
                    activeAlarmNodes = activeAlarmNodes.filter(n => n.osc !== osc);
                };
            });
        });
    } catch (err) { }
}

function startNonstopBell(reasonText) {
    const banner = document.getElementById('alarmBanner');
    const bannerText = document.getElementById('alarmBannerText');
    const bellBtn = document.getElementById('notifBellBtn');

    if (banner && bannerText) {
        bannerText.innerHTML = `&#128276; ${reasonText}`;
        banner.classList.remove('hidden');
    }
    if (bellBtn) {
        bellBtn.classList.add('bell-ringing');
    }

    if (Date.now() < alarmMutedUntil) return;
    if (isBellRinging) return;

    isBellRinging = true;
    if (audioCtx && alarmMasterGain) {
        alarmMasterGain.gain.cancelScheduledValues(audioCtx.currentTime);
        alarmMasterGain.gain.setValueAtTime(1, audioCtx.currentTime);
    }
    playAnnoyingAlarmPulse();
    nonstopRingTimer = setInterval(() => {
        if (Date.now() < alarmMutedUntil) return;
        playAnnoyingAlarmPulse();
    }, 420);
}

function stopNonstopBell() {
    isBellRinging = false;
    if (nonstopRingTimer) {
        clearInterval(nonstopRingTimer);
        nonstopRingTimer = null;
    }
    if (audioCtx && alarmMasterGain) {
        try {
            alarmMasterGain.gain.cancelScheduledValues(audioCtx.currentTime);
            alarmMasterGain.gain.setValueAtTime(0, audioCtx.currentTime);
        } catch (e) { }
    }
    activeAlarmNodes.forEach(({ osc, gain }) => {
        try {
            gain.gain.cancelScheduledValues(0);
            gain.gain.value = 0;
            osc.stop();
        } catch (e) { }
    });
    activeAlarmNodes = [];
    const banner = document.getElementById('alarmBanner');
    const bellBtn = document.getElementById('notifBellBtn');
    if (banner) banner.classList.add('hidden');
    if (bellBtn) bellBtn.classList.remove('bell-ringing');
}

function silenceAlarmTemporarily() {
    alarmMutedUntil = Date.now() + 60 * 1000;
    if (nonstopRingTimer) {
        clearInterval(nonstopRingTimer);
        nonstopRingTimer = null;
    }
    isBellRinging = false;
    showToast('Bell muted for 1 minute.');
}

function normalizeBedLabel(raw) {
    const cleaned = (raw || '').trim().replace(/\s+/g, ' ');
    if (/^\d+$/.test(cleaned)) return `Bed ${cleaned}`;
    const match = cleaned.match(/^bed[-\s]*(\d+)$/i);
    if (match) return `Bed ${match[1]}`;
    return cleaned;
}

function findOccupantForBed(room, bedLabel) {
    const target = normalizeBedLabel(bedLabel).toLowerCase();
    return room.roommates.find(m => normalizeBedLabel(m.bed).toLowerCase() === target) || null;
}

function getEligibleVotersCount(room) {
    return Math.max(1, room.roommates.length - 1);
}

function getMajorityRequired(room) {
    const eligible = getEligibleVotersCount(room);
    return Math.floor(eligible / 2) + 1;
}

function showAuthAlert(targetId, msg, type) {
    const el = document.getElementById(targetId);
    el.textContent = msg;
    el.className = `auth-alert ${type}`;
}

function clearLoginFields() {
    const email = document.getElementById('loginEmail');
    const password = document.getElementById('loginPassword');
    if (email) email.value = '';
    if (password) password.value = '';
}

window.addEventListener('pageshow', clearLoginFields);
window.addEventListener('pagehide', clearLoginFields);

function toggleAuthMode(mode, e) {
    if (e) e.preventDefault();
    document.getElementById('loginAlert').classList.add('hidden');
    document.getElementById('registerAlert').classList.add('hidden');
    document.getElementById('loginBox').classList.toggle('hidden', mode !== 'login');
    document.getElementById('registerBox').classList.toggle('hidden', mode !== 'register');
}

async function handleRegister(e) {
    e.preventDefault();
    const name = document.getElementById('regName').value.trim();
    const nickname = document.getElementById('regNickname').value.trim();
    const email = document.getElementById('regEmail').value.trim().toLowerCase();
    const password = document.getElementById('regPassword').value;

    if (!name || !nickname || !email || !password) { showAuthAlert('registerAlert', 'Complete all registration fields.', 'error'); return; }

    try {
        const response = await postJson('/Account/Register', { name, nickname, email, password });
        if (!response.ok) {
            showAuthAlert('registerAlert', await responseMessage(response, 'Registration failed.'), 'error');
            return;
        }

        e.target.reset();
        toggleAuthMode('login');
        clearLoginFields();
        showAuthAlert('loginAlert', 'Account created. Please sign in with your registered email and password.', 'success');
    } catch (error) {
        showAuthAlert('registerAlert', error.message || 'Registration failed. Please try again.', 'error');
    }
}

async function handleLogin(e) {
    e.preventDefault();
    const email = document.getElementById('loginEmail').value.trim().toLowerCase();
    const password = document.getElementById('loginPassword').value;

    try {
        const response = await postJson('/Account/Login', { email, password });
        if (!response.ok) {
            showAuthAlert('loginAlert', await responseMessage(response, 'Login failed.'), 'error');
            return;
        }

        const account = await response.json();
        clearLoginFields();
        await refreshAntiforgeryToken();
        await restoreAccount(account);
    } catch (error) { showAuthAlert("loginAlert", error.message, "error"); }
}

async function restoreAccount(account) {
    try {
        const displayNick = account.nickname || account.name.split(' ')[0];
        currentUser = { name: account.name, short: displayNick, nickname: displayNick, email: account.email, bed: 'Bed 1', role: 'Dormmate' };
        clearLoginFields();
        document.getElementById('loginAlert').classList.add('hidden');
        document.getElementById('joinDormAlert').classList.add('hidden');
        await syncWithServer();

        const alreadyInRoom = existingDormRooms.find(room =>
            room.roommates.some(member => member.email && member.email.toLowerCase() === account.email.toLowerCase())
        );
        if (alreadyInRoom) {
            const memberRecord = alreadyInRoom.roommates.find(member => member.email.toLowerCase() === account.email.toLowerCase());
            currentUser.bed = memberRecord.bed;
            currentUser.role = memberRecord.role;
            activeRoomId = alreadyInRoom.id;
            openMainAppForRoom(alreadyInRoom);
            showToast(`Connected to ${alreadyInRoom.hall} · Dorm ${alreadyInRoom.room}.`);
            return;
        }

        document.getElementById('onboardUserLabel').textContent = `${account.name} (@${displayNick})`;
        document.getElementById('onboardFirstName').textContent = displayNick;
        document.getElementById('authScreen').classList.add('hidden');
        document.getElementById('onboardingScreen').classList.remove('hidden');
    } catch (error) {
        showAuthAlert('loginAlert', error.message || 'Login failed. Please try again.', 'error');
    }
}

async function enterDashboard(e, role) {
    e.preventDefault();
    const alertId = role === 'Admin' ? 'createDormAlert' : 'joinDormAlert';
    const joinAlert = document.getElementById(alertId);
    joinAlert.classList.add('hidden');

    try {
        let response;
        if (role === 'Admin') {
            const hall = document.getElementById('hallInput').value.trim();
            const room = document.getElementById('roomInput').value.trim();
            if (!hall || !room) { showAuthAlert(alertId, 'Enter the dormitory/unit name and dorm number.', 'error'); return; }
            response = await postJson('/Membership/CreateRoom', { hall, room });
        } else {
            const code = document.getElementById('inviteCodeInput').value.trim().toUpperCase();
            const bed = normalizeBedLabel(document.getElementById('bedInput').value.trim());
            if (!code || !bed) {
                showAuthAlert(alertId, 'Enter a valid dorm invite code and an unoccupied bed.', 'error');
                return;
            }
            response = await postJson('/Membership/JoinRoom', { code, bed });
        }

        if (!response.ok) {
            showAuthAlert(alertId, await responseMessage(response, 'Unable to connect to the dorm.'), 'error');
            return;
        }

        const data = await response.json();
        const dorm = data.room;
        existingDormRooms = [dorm];
        // Server is the authoritative store; avoid browser quota limits for photos.
        const member = dorm.roommates.find(item => item.email.toLowerCase() === currentUser.email.toLowerCase());
        currentUser.bed = member.bed;
        currentUser.role = member.role;
        activeRoomId = dorm.id;
        openMainAppForRoom(dorm);
    } catch (error) {
        showAuthAlert(alertId, error.message || 'Unable to connect to the dorm.', 'error');
    }
}

function openMainAppForRoom(room) {
    document.getElementById('headerUserName').textContent = currentUser.short;
    const displayRole = currentUser.role === 'Room Admin' ? 'Dorm Admin' : 'Dormmate';
    document.getElementById('headerUserRole').textContent = `${currentUser.bed} / ${displayRole}`;
    document.getElementById('headerCycleLabel').textContent = `↻ Rotation: ${getCycleLabel(room)}`;
    document.getElementById('dashHeaderTitle').textContent = `Dorm ${room.room} · Chore Dashboard`;
    document.getElementById('dashHeaderSub').textContent = `Shared tasks and live timers for ${room.hall}, Dorm ${room.room}.`;
    document.getElementById('settingsRoomName').value = room.room;
    document.getElementById('settingsHallName').value = room.hall;
    document.getElementById('settingsInviteCode').textContent = room.code;
    document.getElementById('membersRoomLabel').textContent = `${room.hall} · Dorm ${room.room}`;

    setDefaultTodayDeadlineInput();

    document.getElementById('onboardingScreen').classList.add('hidden');
    document.getElementById('authScreen').classList.add('hidden');
    document.getElementById('mainApp').classList.remove('hidden');

    startLiveCountdownTicker();
    renderAll();
}

async function logout() {
    try {
        const response = await postJson('/Account/Logout');
        if (!response.ok) {
            showToast(await responseMessage(response, 'Unable to sign out securely.'));
            return;
        }
        await refreshAntiforgeryToken();
    } catch (error) {
        showToast(error.message || 'Unable to sign out securely.');
        return;
    }

    closeCamera();
    stopNonstopBell();
    if (countdownInterval) clearInterval(countdownInterval);
    activeRoomId = null;
    existingDormRooms = [];
    localStorage.setItem(STORAGE_ROOMS_KEY, '[]');
    document.getElementById('mainApp').classList.add('hidden');
    document.getElementById('onboardingScreen').classList.add('hidden');
    document.getElementById('authScreen').classList.remove('hidden');
    currentUser = { name: '', short: '', email: '', bed: 'Bed 1', role: 'Dormmate' };
    clearLoginFields();
    clearEvidence();
    toggleAuthMode('login');
    document.getElementById('loginAlert').classList.add('hidden');
    showToast('Signed out of Hating Kapatid.');
}

async function editDormmateBed(encodedEmail) {
    const email = decodeURIComponent(encodedEmail);
    const room = getActiveRoom();
    const member = room && room.roommates.find(item => item.email.toLowerCase() === email.toLowerCase());
    if (!member) return;

    editingMemberEmail = member.email;
    document.getElementById('editMemberName').value = member.name;
    document.getElementById('editMemberNickname').value = member.short;
    document.getElementById('editMemberBed').value = member.bed;
    document.getElementById('memberDialogError').textContent = '';
    document.getElementById('memberDialog').showModal();
}
let editingMemberEmail;
async function saveDormmateEdit(event) {
    event.preventDefault();
    const form = event.currentTarget;
    const errorBox = document.getElementById('memberDialogError');
    const member = getActiveRoom()?.roommates.find(m => m.email === editingMemberEmail);
    if (!member) { errorBox.textContent = 'Dormmate no longer exists.'; return; }
    const name = document.getElementById('editMemberName').value.trim();
    const nickname = document.getElementById('editMemberNickname').value.trim();
    const bed = normalizeBedLabel(document.getElementById('editMemberBed').value.trim());
    if (!name || !nickname || !bed) { errorBox.textContent = 'Complete all fields.'; return; }
    const button = form.querySelector('[type=submit]'); button.disabled = true;
    try {
        const response = await postJson('/Membership/UpdateMember', { email: member.email, bed, name: name.trim(), nickname: nickname.trim() });
        if (!response.ok) {
            errorBox.textContent = await responseMessage(response, 'Dormmate details could not be updated.');
            return;
        }

        const data = await response.json();
        existingDormRooms = [data.room];
        // Server is the authoritative store; avoid browser quota limits for photos.
        const updatedMember = data.room.roommates.find(item => item.email.toLowerCase() === currentUser.email.toLowerCase());
        currentUser.name = updatedMember.name; currentUser.short = updatedMember.short;
        document.getElementById("headerUserName").textContent = currentUser.short;
        currentUser.bed = updatedMember.bed;
        currentUser.role = updatedMember.role;
        const displayRole = currentUser.role === 'Room Admin' ? 'Dorm Admin' : 'Dormmate';
        document.getElementById('headerUserRole').textContent = `${currentUser.bed} / ${displayRole}`;
        document.getElementById("memberDialog").close();
        showToast("Dormmate details updated.");
        renderAll();
    } catch (error) {
        errorBox.textContent = error.message || 'Dormmate details could not be updated.';
    } finally { button.disabled = false; }
}

async function leaveDorm() {
    const isAdmin = currentUser.role === 'Room Admin';
    const message = isAdmin
        ? 'Leave this dorm? The next dormmate will become admin. If you are the last member, the dorm will be removed.'
        : 'Leave this dorm? You will need a valid invite code to join again.';
    if (!await appConfirm(message)) return;

    try {
        const response = await postJson('/Membership/LeaveRoom');
        if (!response.ok) {
            showToast(await responseMessage(response, 'Unable to leave this dorm.'));
            return;
        }

        activeRoomId = null;
        existingDormRooms = [];
        clearEvidence();
        localStorage.setItem(STORAGE_ROOMS_KEY, '[]');
        currentUser.bed = 'Bed 1';
        currentUser.role = 'Dormmate';
        document.getElementById('mainApp').classList.add('hidden');
        document.getElementById('onboardUserLabel').textContent = `${currentUser.name} (@${currentUser.nickname})`;
        document.getElementById('onboardFirstName').textContent = currentUser.nickname;
        document.getElementById('onboardingScreen').classList.remove('hidden');
        showToast('You have left the dorm.');
    } catch (error) {
        showToast(error.message || 'Unable to leave this dorm.');
    }
}

function switchPage(pageId) {
    if (!document.getElementById(`page-${pageId}`)) return;
    history.replaceState(null, "", `?tab=${encodeURIComponent(pageId)}`);
    closeCamera();
    document.querySelectorAll('.page-content > section').forEach(sec => sec.classList.add('hidden'));
    document.getElementById(`page-${pageId}`).classList.remove('hidden');
    if (pageId === 'createchore') setDefaultTodayDeadlineInput();
    document.querySelectorAll('.nav-link').forEach(btn => {
        btn.classList.toggle('active', btn.dataset.page === pageId);
    });
    renderAll();
}

function notifyAllRoommates(room, htmlText, meta = {}) {
    const recipients = room.roommates.map(r => r.email || r.name);
    room.notifications.unshift({
        id: Date.now() + Math.random(),
        text: htmlText,
        time: new Date().toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }),
        unreadBy: recipients,
        verificationId: meta.verificationId || null,
        targetVerificationId: meta.targetVerificationId || meta.verificationId || null,
        choreTitle: meta.choreTitle || null,
        userVotes: {},
        ringOnceForOthers: Boolean(meta.ringOnceForOthers),
        actorKey: meta.actorKey || null
    });
}

function renderNotifications() {
    const room = getActiveRoom();
    if (!room) return;
    const userKey = currentUser.email || currentUser.name;
    const unreadCount = room.notifications.filter(n =>
        Array.isArray(n.unreadBy) ? n.unreadBy.includes(userKey) : n.unread
    ).length;

    document.getElementById('notifCount').textContent = unreadCount;
    document.getElementById('notifHeaderCount').textContent = unreadCount;

    const list = document.getElementById('notifList');
    if (room.notifications.length === 0) {
        list.innerHTML = '<div class="notif-item" style="color: var(--text-muted); text-align: center;">No notifications yet.</div>';
    } else {
        const majorityNeeded = getMajorityRequired(room);
        const eligibleVoters = getEligibleVotersCount(room);

        list.innerHTML = room.notifications.map(n => {
            const isUnread = Array.isArray(n.unreadBy) ? n.unreadBy.includes(userKey) : n.unread;
            let actionHtml = '';

            if (n.verificationId) {
                const vItem = room.verificationQueue.find(v => v.id === n.verificationId);
                const userVoteMap = n.userVotes || {};
                const mySavedVote = userVoteMap[userKey];

                if (mySavedVote) {
                    const taskLabel = n.choreTitle || (vItem ? vItem.chore : 'Task');
                    if (mySavedVote === 'approved') {
                        actionHtml = `<div style="margin-top:0.45rem;font-size:0.8rem;color:var(--success-text);font-weight:700;">&#x2713; ${taskLabel} approved</div>`;
                    } else {
                        actionHtml = `<div style="margin-top:0.45rem;font-size:0.8rem;color:var(--danger-text);font-weight:700;">&#x2715; ${taskLabel} rejected</div>`;
                    }
                } else if (vItem) {
                    const isDoer = normalizeBedLabel(vItem.submitterBed).toLowerCase() === normalizeBedLabel(currentUser.bed).toLowerCase();
                    const voterLabel = `${currentUser.name} (${currentUser.bed})`;
                    const votedApprove = vItem.approvals.includes(voterLabel);
                    const votedReject = vItem.rejections.includes(voterLabel);

                    if (isDoer) {
                        actionHtml = `<div style="margin-top:0.45rem;font-size:0.76rem;color:var(--primary);font-weight:600;">Your submission (${vItem.approvals.length}/${majorityNeeded} dormmate approvals)</div>`;
                    } else if (votedApprove || votedReject) {
                        actionHtml = `<div style="margin-top:0.45rem;font-size:0.8rem;color:${votedApprove ? 'var(--success-text)' : 'var(--danger-text)'};font-weight:700;">${votedApprove ? '&#x2713; ' + vItem.chore + ' approved' : '&#x2715; ' + vItem.chore + ' rejected'}</div>`;
                    } else {
                        actionHtml = `
                            <div class="notif-vote-actions">
                                <button type="button" class="btn-notif-approve" onclick="voteFromNotification(event, ${vItem.id}, true)">
                                    &#x2713; Approve
                                </button>
                                <button type="button" class="btn-notif-reject" onclick="voteFromNotification(event, ${vItem.id}, false)">
                                    &#x2715; Reject
                                </button>
                                <span style="font-size:0.74rem;color:var(--text-muted);">${vItem.approvals.length}/${majorityNeeded} needed (${eligibleVoters} voters)</span>
                            </div>
                        `;
                    }
                } else {
                    const taskLabel = n.choreTitle || 'Task';
                    actionHtml = `<div style="margin-top:0.35rem;font-size:0.78rem;color:var(--success-text);font-weight:600;">&#x2713; ${taskLabel} approved</div>`;
                }
            }

            return `
                <div class="notif-item ${isUnread ? 'unread' : ''}">
                    <div>${n.text}</div>
                    ${actionHtml}
                    <small>${n.time}</small>
                </div>
            `;
        }).join('');
    }
}

function toggleNotif(e) {
    e.stopPropagation();
    document.getElementById('notifDropdown').classList.toggle('show');
}
document.addEventListener('click', () => document.getElementById('notifDropdown').classList.remove('show'));

function markAllRead(e) {
    e.preventDefault();
    const room = getActiveRoom();
    if (!room) return;
    const userKey = currentUser.email || currentUser.name;
    room.notifications.forEach(n => {
        if (Array.isArray(n.unreadBy)) {
            n.unreadBy = n.unreadBy.filter(u => u !== userKey);
        } else {
            n.unread = false;
        }
    });
    persistStorage();
    renderNotifications();
}

function formatRemainingTime(deadlineIso, status, completedAt) {
    if (status === 'Completed') {
        return `<span class="timer-pill timer-stopped">&#x2713; Stopped (Majority Approved)</span>`;
    }
    if (!deadlineIso) {
        return `<span class="timer-pill timer-running">No deadline set</span>`;
    }

    const deadlineMs = new Date(deadlineIso).getTime();
    const diffMs = deadlineMs - Date.now();
    const isPending = status === 'Pending Verification';

    if (diffMs <= 0) {
        const overMins = Math.floor(Math.abs(diffMs) / 60000);
        const overHrs = Math.floor(overMins / 60);
        const remMins = overMins % 60;
        const label = overHrs > 0 ? `Overdue by ${overHrs}h ${remMins}m` : `Overdue by ${remMins}m`;
        return `<span class="timer-pill timer-overdue">&#x23F1; ${label}${isPending ? ' (Awaiting Majority)' : ''}</span>`;
    }

    const totalSec = Math.floor(diffMs / 1000);
    const days = Math.floor(totalSec / 86400);
    const hrs = Math.floor((totalSec % 86400) / 3600);
    const mins = Math.floor((totalSec % 3600) / 60);
    const secs = totalSec % 60;

    let timeStr = '';
    if (days > 0) timeStr = `${days}d ${hrs}h ${mins}m`;
    else if (hrs > 0) timeStr = `${hrs}h ${mins}m ${secs}s`;
    else timeStr = `${mins}m ${secs}s`;

    if (isPending) {
        return `<span class="timer-pill timer-pending">&#x23F3; ${timeStr} left (Running until majority votes)</span>`;
    }
    return `<span class="timer-pill timer-running">&#x23F1; ${timeStr} left</span>`;
}

function setDefaultTodayDeadlineInput() {
    const now = new Date();
    const target = new Date(now.getTime() + 2 * 60 * 60 * 1000);
    let hh = target.getHours();
    let mm = target.getMinutes();
    if (target.toDateString() !== now.toDateString()) {
        hh = 23;
        mm = 59;
    }
    const timeEl = document.getElementById('newChoreDeadlineTime');
    if (timeEl) {
        timeEl.value = `${String(hh).padStart(2, '0')}:${String(mm).padStart(2, '0')}`;
    }
    const hintEl = document.getElementById('todayDateHint');
    if (hintEl) {
        hintEl.textContent = `Applies to today (${now.toLocaleDateString('en-US', { month: 'short', day: 'numeric', year: 'numeric' })}) only.`;
    }
}

function buildTodayDeadlineIso(timeStr) {
    if (!timeStr) return null;
    const [hh, mm] = timeStr.split(':').map(Number);
    const d = new Date();
    d.setHours(hh, mm, 0, 0);
    return d.toISOString();
}

function formatDeadlineLabel(deadlineIso) {
    if (!deadlineIso) return 'No deadline';
    const d = new Date(deadlineIso);
    const isToday = d.toDateString() === new Date().toDateString();
    const dayPart = isToday ? 'Today' : d.toLocaleDateString('en-US', { month: 'short', day: 'numeric' });
    return dayPart + ' · ' + d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
}

function evaluateBellAlarms(room) {
    if (!room || !currentUser || !currentUser.name) {
        stopNonstopBell();
        return;
    }

    const nowMs = Date.now();
    const TEN_MINS_MS = 10 * 60 * 1000;
    const voterLabel = `${currentUser.name} (${currentUser.bed})`;
    let urgentReason = null;

    const myUserKey = (currentUser.email || currentUser.name).toLowerCase();
    const myBedKey = normalizeBedLabel(currentUser.bed).toLowerCase();

    for (let idx = 0; idx < room.chores.length; idx++) {
        const chore = room.chores[idx];
        if (chore.status === 'Completed' || !chore.deadlineIso) continue;

        if ((Array.isArray(chore.votedUserKeys) && chore.votedUserKeys.includes(myUserKey)) ||
            (Array.isArray(chore.votedBeds) && chore.votedBeds.includes(myBedKey))) {
            continue;
        }

        const remainingMs = new Date(chore.deadlineIso).getTime() - nowMs;
        const assignee = getChoreAssignee(room, chore, idx);
        const isDoer = normalizeBedLabel(assignee.bed).toLowerCase() === myBedKey ||
            (assignee.email && currentUser.email && assignee.email.toLowerCase() === currentUser.email.toLowerCase());

        if (remainingMs <= TEN_MINS_MS && (chore.status === 'Assigned' || chore.status === 'Resubmission Needed')) {
            if (isDoer) {
                urgentReason = `URGENT (${chore.title}): Less than 10 minutes left! Complete and submit photo proof to stop the bell.`;
                break;
            }
        }

        if (remainingMs <= TEN_MINS_MS && chore.status === 'Pending Verification') {
            const vItem = room.verificationQueue.find(v => v.choreId === chore.id);
            const submitterBedKey = vItem ? normalizeBedLabel(vItem.submitterBed).toLowerCase() : '';
            const isSubmitter = isDoer || (submitterBedKey && submitterBedKey === myBedKey);

            if (!isSubmitter) {
                const userPrefix = `${currentUser.name} (`;
                const alreadyVoted = vItem && (
                    (Array.isArray(vItem.votedUserKeys) && vItem.votedUserKeys.includes(myUserKey)) ||
                    (Array.isArray(vItem.votedBeds) && vItem.votedBeds.includes(myBedKey)) ||
                    vItem.approvals.includes(voterLabel) ||
                    vItem.rejections.includes(voterLabel) ||
                    vItem.approvals.some(v => v.startsWith(userPrefix)) ||
                    vItem.rejections.some(v => v.startsWith(userPrefix))
                );
                if (!alreadyVoted) {
                    const submitterLabel = vItem ? vItem.submitterName : assignee.name;
                    urgentReason = `VOTE NOW (${chore.title}): Under 10 minutes left! Approve or reject ${submitterLabel}'s proof to stop the bell.`;
                    break;
                }
            }
        }
    }

    if (urgentReason) {
        startNonstopBell(urgentReason);
    } else {
        stopNonstopBell();
    }
}

function startLiveCountdownTicker() {
    if (countdownInterval) clearInterval(countdownInterval);
    const tick = () => {
        const room = getActiveRoom();
        if (!room) return;
        document.querySelectorAll('[data-timer-chore-id]').forEach(el => {
            const cId = Number(el.getAttribute('data-timer-chore-id'));
            const chore = room.chores.find(c => c.id === cId);
            if (chore) {
                el.innerHTML = formatRemainingTime(chore.deadlineIso, chore.status, chore.completedAt);
            }
        });
        evaluateBellAlarms(room);
    };
    tick();
    countdownInterval = setInterval(tick, 1000);
}

function renderSharedAreasDropdown(selectedVal = null) {
    const room = getActiveRoom();
    if (!room) return;
    const select = document.getElementById('newChoreArea');
    const allAreas = [...DEFAULT_AREAS, ...room.customAreas];
    select.innerHTML = allAreas.map(a => `<option value="${a}">${a}</option>`).join('') +
        `<option value="__ADD_CUSTOM__">+ Add custom area...</option>`;

    if (selectedVal && allAreas.includes(selectedVal)) {
        select.value = selectedVal;
    }

    const listWrap = document.getElementById('customAreasListWrap');
    const chips = document.getElementById('customAreasChips');
    if (room.customAreas.length > 0) {
        listWrap.classList.remove('hidden');
        chips.innerHTML = room.customAreas.map((area, i) => `
            <span class="area-chip">${area} <button type="button" onclick="removeCustomArea(${i})">&times;</button></span>
        `).join('');
    } else {
        listWrap.classList.add('hidden');
    }

    const assigneeSelect = document.getElementById('newChoreAssignee');
    if (assigneeSelect) {
        assigneeSelect.innerHTML = room.roommates.map((r, idx) =>
            `<option value="${idx}">${r.name} (${r.bed})</option>`
        ).join('');
    }
}

function toggleCustomAreaInput() {
    const val = document.getElementById('newChoreArea').value;
    const box = document.getElementById('customAreaBox');
    if (val === '__ADD_CUSTOM__') {
        box.classList.remove('hidden');
        document.getElementById('customAreaInput').focus();
    } else {
        box.classList.add('hidden');
    }
}

function saveCustomArea() {
    const room = getActiveRoom();
    if (!room) return;
    const input = document.getElementById('customAreaInput');
    const name = input.value.trim();
    if (!name) return;
    const exists = [...DEFAULT_AREAS, ...room.customAreas].some(a => a.toLowerCase() === name.toLowerCase());
    if (!exists) {
        room.customAreas.push(name);
        persistStorage();
    }
    input.value = '';
    document.getElementById('customAreaBox').classList.add('hidden');
    renderSharedAreasDropdown(name);
    showToast(`Added "${name}" to Shared Areas.`);
}

function removeCustomArea(idx) {
    const room = getActiveRoom();
    if (!room) return;
    room.customAreas.splice(idx, 1);
    persistStorage();
    renderSharedAreasDropdown();
}

function triggerUpload() {
    if (uploadedDataUrl.length >= 5) {
        showToast('Maximum 5 photos. Change or remove a selected photo to continue.');
        return;
    }
    closeCamera();
    const input = document.getElementById('photoFileInput');
    input.value = '';
    input.click();
}

function changeEvidencePhoto(index) {
    if (!Number.isInteger(index) || index < 0 || index >= uploadedDataUrl.length) return;
    closeCamera();
    pendingPhotoChange = { index, source: uploadedDataUrl[index], generation: evidenceGeneration, revision: evidenceRevision };
    const input = document.getElementById('changePhotoInput');
    input.value = '';
    input.click();
}

function previewSelectedFile(input) {
    return handleMultiplePhotos(input);
}

async function openCamera() {
    if (uploadedDataUrl.length >= 5) {
        showToast('Maximum 5 photos. Change or remove a selected photo to continue.');
        return;
    }
    const isMobile = /Android|iPhone|iPad|iPod/i.test(navigator.userAgent);
    if (isMobile || !navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
        document.getElementById('mobileCameraInput').click();
        return;
    }
    try {
        closeCamera();
        activeStream = await navigator.mediaDevices.getUserMedia({ video: { facingMode: 'environment' }, audio: false });
        document.getElementById('cameraVideo').srcObject = activeStream;
        document.getElementById('cameraBox').classList.remove('hidden');
    } catch (err) {
        document.getElementById('mobileCameraInput').click();
    }
}

function capturePhoto() {
    const video = document.getElementById('cameraVideo');
    const canvas = document.getElementById('cameraCanvas');
    if (!video.videoWidth) return;
    canvas.width = video.videoWidth;
    canvas.height = video.videoHeight;
    canvas.getContext('2d').drawImage(video, 0, 0, canvas.width, canvas.height);
    const dataUrl = canvas.toDataURL('image/jpeg', 0.85);
    const time = new Date().toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
    setEvidencePreview(dataUrl, `Captured via camera (${time})`);
    closeCamera();
}

function closeCamera() {
    if (activeStream) {
        activeStream.getTracks().forEach(t => t.stop());
        activeStream = null;
    }
    document.getElementById('cameraBox').classList.add('hidden');
}

function validEvidenceDataUrl(dataUrl) {
    return typeof dataUrl === 'string' &&
        /^data:image\/(jpeg|png|webp);base64,[A-Za-z0-9+/=]+$/.test(dataUrl) &&
        dataUrl.length <= 2800000;
}

function setEvidencePreview(dataUrl, label) {
    if (uploadedDataUrl.length >= 5) { showToast("Maximum 5 photos."); return; }
    if (!validEvidenceDataUrl(dataUrl)) { showToast("Photo must be JPG, PNG or WebP up to 2 MB."); return; }
    uploadedDataUrl.push(dataUrl);
    renderEvidencePreview();
}

function renderEvidencePreview() {
    const hasPhotos = uploadedDataUrl.length > 0;
    const isFull = uploadedDataUrl.length >= 5;
    document.getElementById('evidenceEmptyText').classList.toggle('hidden', hasPhotos);
    document.getElementById('evidencePreviewContainer').classList.toggle('hidden', !hasPhotos);
    document.getElementById('uploadPhotosButton').classList.toggle('hidden', hasPhotos);
    document.getElementById('addEvidencePhotoButton').disabled = isFull;
    document.getElementById('takePictureButton').disabled = isFull;
    document.getElementById('evidencePreviewImg').innerHTML = uploadedDataUrl.map((src, index) =>
        `<div class="evidence-tile">
            <img class="preview-img" src="${src}" alt="Selected evidence photo ${index + 1}">
            <div class="evidence-tile-actions">
                <button type="button" class="btn-outline evidence-change" onclick="changeEvidencePhoto(${index})" aria-label="Change photo ${index + 1}">Change Photo</button>
                <button type="button" class="btn-danger-outline evidence-remove" onclick="removeEvidencePhoto(${index})" aria-label="Remove photo ${index + 1}">Remove</button>
            </div>
        </div>`).join('');
    document.getElementById('photoFileName').textContent = `${uploadedDataUrl.length} of 5 photos selected`;
}

function removeEvidencePhoto(index) {
    if (!Number.isInteger(index) || index < 0 || index >= uploadedDataUrl.length) return;
    evidenceRevision++;
    pendingPhotoChange = null;
    uploadedDataUrl.splice(index, 1);
    renderEvidencePreview();
}

function clearEvidence() {
    evidenceGeneration++;
    evidenceRevision++;
    pendingPhotoChange = null;
    uploadedDataUrl = [];
    document.getElementById('photoFileInput').value = '';
    document.getElementById('mobileCameraInput').value = '';
    document.getElementById('changePhotoInput').value = '';
    renderEvidencePreview();
}

function wrapRotationIndex(value, count) {
    const n = Math.max(1, Math.trunc(Number(count) || 1));
    const index = Number.isFinite(Number(value)) ? Math.trunc(Number(value)) : 0;
    return ((index % n) + n) % n;
}

function getRotationCount(room) {
    return Math.max(1, room?.roommates?.length || 0);
}

function getCycleOffset(room) {
    return wrapRotationIndex(room?.cycleOffset, getRotationCount(room));
}

function getCycleLabel(room) {
    return `Cycle ${getCycleOffset(room) + 1} of ${getRotationCount(room)}`;
}

function getRotationPreview(room) {
    const count = room.roommates.length;
    return Array.from({ length: count }, (_, step) => ({
        offset: wrapRotationIndex(getCycleOffset(room) + step, count),
        step
    }));
}

function getAssignmentBaseIndex(room, currentIndex) {
    return wrapRotationIndex(currentIndex - getCycleOffset(room), getRotationCount(room));
}

function getChoreAssignee(room, chore, idx, offset = getCycleOffset(room)) {
    if (!room.roommates || room.roommates.length === 0) {
        return { name: 'Unassigned', short: 'Unassigned', bed: 'No Bed', email: '' };
    }
    const baseIdx = typeof chore.assignedIndex === 'number' ? chore.assignedIndex : idx;
    return room.roommates[wrapRotationIndex(baseIdx + offset, room.roommates.length)];
}

function submitPhotoProof(e) {
    e.preventDefault();
    const room = getActiveRoom();
    if (!room) return;
    const selectEl = document.getElementById('proofTaskSelect');
    if (!selectEl.value) {
        showToast('No active task available to submit proof for.');
        return;
    }
    if (!uploadedDataUrl.length) {
        showToast('Please upload a photo or take a picture first.');
        return;
    }

    const taskId = Number(selectEl.value);
    const choreIdx = room.chores.findIndex(c => c.id === taskId);
    const chore = room.chores[choreIdx];
    if (!isChoreEditable(chore)) { showToast('This chore already has a submission or is completed.'); return; }

    const assignee = getChoreAssignee(room, chore, choreIdx);
    const note = document.getElementById('proofNoteInput').value.trim() || 'Completed and attached photo proof.';

    chore.status = 'Pending Verification';
    chore.votedUserKeys = [];
    chore.votedBeds = [];

    room.verificationQueue = room.verificationQueue.filter(v => v.choreId !== chore.id);

    const majorityNeeded = getMajorityRequired(room);
    const verificationId = Date.now();

    room.verificationQueue.unshift({
        id: verificationId,
        choreId: chore.id,
        chore: chore.title,
        submitter: `${assignee.name} (${assignee.bed})`,
        submitterName: assignee.name,
        submitterBed: assignee.bed,
        time: new Date().toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }),
        note: note,
        images: [...uploadedDataUrl],
        approvals: [],
        rejections: []
    });

    const eligibleVoters = getEligibleVotersCount(room);

    playSingleBellDing();
    notifyAllRoommates(
        room,
        `&#128247; <strong>${assignee.name}</strong> finished <strong>${chore.title}</strong> and submitted photo proof! Approve or reject below (${majorityNeeded}/${eligibleVoters} votes needed).`,
        {
            verificationId: verificationId,
            choreTitle: chore.title,
            ringOnceForOthers: true,
            actorKey: currentUser.email || currentUser.name
        }
    );

    selectedVerifyIdx = 0;
    document.getElementById('proofNoteInput').value = '';
    clearEvidence();
    persistStorage();
    showToast('Photo submitted! Every dormmate was notified. Timer continues until majority approves.');
    switchPage('verify');
}

function voteFromNotification(e, verificationId, approved) {
    if (e) e.stopPropagation();
    castMajorityVote(approved, verificationId);
}

function castMajorityVote(approved, targetVerificationId = null) {
    const room = getActiveRoom();
    if (!room) return;
    const itemIdx = targetVerificationId !== null
        ? room.verificationQueue.findIndex(v => v.id === targetVerificationId)
        : selectedVerifyIdx;
    const item = room.verificationQueue[itemIdx];
    if (!item) return;

    const isSubmitter = normalizeBedLabel(item.submitterBed).toLowerCase() === normalizeBedLabel(currentUser.bed).toLowerCase();
    if (isSubmitter) {
        showToast('You cannot vote on your own completed chore. Waiting for your dormmates to vote.');
        return;
    }

    const voterName = currentUser.name;
    const voterLabel = `${currentUser.name} (${currentUser.bed})`;
    const userKey = currentUser.email || currentUser.name;
    const lowerUserKey = userKey.toLowerCase();

    item.approvals = item.approvals.filter(v => v !== voterLabel);
    item.rejections = item.rejections.filter(v => v !== voterLabel);

    const lowerBedKey = normalizeBedLabel(currentUser.bed).toLowerCase();
    if (!Array.isArray(item.votedUserKeys)) item.votedUserKeys = [];
    if (!item.votedUserKeys.includes(lowerUserKey)) item.votedUserKeys.push(lowerUserKey);
    if (!Array.isArray(item.votedBeds)) item.votedBeds = [];
    if (!item.votedBeds.includes(lowerBedKey)) item.votedBeds.push(lowerBedKey);

    if (approved) {
        item.approvals.push(voterLabel);
    } else {
        item.rejections.push(voterLabel);
    }

    const eligibleVoters = getEligibleVotersCount(room);
    const majorityNeeded = getMajorityRequired(room);
    const chore = room.chores.find(c => c.id === item.choreId);
    if (chore) {
        if (!Array.isArray(chore.votedUserKeys)) chore.votedUserKeys = [];
        if (!chore.votedUserKeys.includes(lowerUserKey)) chore.votedUserKeys.push(lowerUserKey);
        if (!Array.isArray(chore.votedBeds)) chore.votedBeds = [];
        if (!chore.votedBeds.includes(lowerBedKey)) chore.votedBeds.push(lowerBedKey);
    }

    room.notifications.forEach(n => {
        if (n.verificationId === item.id) {
            if (!n.userVotes) n.userVotes = {};
            n.userVotes[userKey] = approved ? 'approved' : 'rejected';
        }
    });

    stopNonstopBell();

    if (item.approvals.length >= majorityNeeded) {
        if (chore) {
            chore.status = 'Completed';
            chore.completedAt = new Date().toISOString();
        }
        const member = room.roommates.find(r => r.bed === item.submitterBed);
        if (member) {
            member.assigned += 1;
            member.completed += 1;
        }
        room.historyLogs.unshift({
            chore: item.chore,
            by: item.submitter,
            votes: `${item.approvals.length}/${eligibleVoters} Dormmates Approved`,
            date: new Date().toLocaleDateString('en-US', { month: 'short', day: 'numeric', year: 'numeric' }) + ' · ' +
                new Date().toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }),
            status: 'Majority Approved'
        });
        notifyAllRoommates(
            room,
            `&#x2705; <strong>${item.chore}</strong> approved (${item.approvals.length}/${eligibleVoters} votes) — timer stopped!`
        );
        room.verificationQueue.splice(itemIdx, 1);
        selectedVerifyIdx = 0;
        persistStorage();
        stopNonstopBell();
        evaluateBellAlarms(room);
        showToast(`Majority approved "${item.chore}"! Timer stopped.`);
        renderAll();
        return;
    }

    if (item.rejections.length >= majorityNeeded) {
        if (chore) {
            chore.status = 'Resubmission Needed';
        }
        notifyAllRoommates(
            room,
            `&#x274C; Majority rejected photo proof for <strong>${item.chore}</strong>. Timer is still running — resubmission required.`
        );
        room.verificationQueue.splice(itemIdx, 1);
        selectedVerifyIdx = 0;
        persistStorage();
        stopNonstopBell();
        evaluateBellAlarms(room);
        showToast(`Majority rejected "${item.chore}". Timer continues running.`);
        renderAll();
        return;
    }

    notifyAllRoommates(
        room,
        `&#128499; <strong>${voterName}</strong> voted to ${approved ? 'approve' : 'reject'} <strong>${item.chore}</strong> (${item.approvals.length}/${majorityNeeded} approvals needed — waiting on remaining dormmates).`,
        {
            ringOnceForOthers: true,
            actorKey: currentUser.email || currentUser.name,
            targetVerificationId: item.id
        }
    );
    persistStorage();
    stopNonstopBell();
    evaluateBellAlarms(room);
    showToast(`Vote recorded (${item.approvals.length}/${majorityNeeded} approvals). Bell stopped for you!`);
    renderAll();
}

function simulateRotation() {
    const room = getActiveRoom();
    if (!room) return;
    if (room.roommates.length < 2) {
        showToast('At least two dormmates are needed to rotate assignments.');
        return;
    }
    if (room.chores.length === 0) {
        showToast('Add at least one dorm chore first to rotate schedules.');
        return;
    }

    room.cycleOffset = wrapRotationIndex(getCycleOffset(room) + 1, room.roommates.length);
    const label = getCycleLabel(room);
    notifyAllRoommates(room, `Rotated chore assignments to <strong>${label}</strong>.`);
    persistStorage();
    renderAll();
    showToast(room.cycleOffset === 0
        ? `Full rotation completed. Back to ${label}.`
        : `Simulated next week: ${label}.`);
}

function addNewChore(e) {
    e.preventDefault();
    const room = getActiveRoom();
    if (!room) return;
    const title = document.getElementById('newChoreTitle').value.trim();
    let area = document.getElementById('newChoreArea').value;

    if (area === '__ADD_CUSTOM__') {
        const typed = document.getElementById('customAreaInput').value.trim();
        if (!typed) {
            showToast('Please enter a name for the custom area.');
            return;
        }
        if (![...DEFAULT_AREAS, ...room.customAreas].some(a => a.toLowerCase() === typed.toLowerCase())) {
            room.customAreas.push(typed);
        }
        area = typed;
        document.getElementById('customAreaInput').value = '';
        document.getElementById('customAreaBox').classList.add('hidden');
    }

    const assigneeValue = document.getElementById('newChoreAssignee').value;
    const currentAssigneeIndex = Number(assigneeValue);
    if (assigneeValue === '' || !Number.isInteger(currentAssigneeIndex) ||
        currentAssigneeIndex < 0 || currentAssigneeIndex >= room.roommates.length) {
        showToast('Please select a dormmate for this chore.');
        return;
    }
    const assignedIndex = getAssignmentBaseIndex(room, currentAssigneeIndex);
    const deadlineTime = document.getElementById('newChoreDeadlineTime').value;
    const deadlineIso = buildTodayDeadlineIso(deadlineTime);
    const freq = document.getElementById('newChoreFreq').value;

    if (!deadlineIso) {
        showToast('Please set a deadline time for today.');
        return;
    }

    const newChore = {
        id: Date.now(),
        title,
        area,
        assignedIndex,
        deadlineIso,
        freq,
        status: 'Assigned'
    };

    room.chores.push(newChore);
    const assignee = getChoreAssignee(room, newChore, room.chores.length - 1);

    document.getElementById('newChoreTitle').value = '';
    notifyAllRoommates(
        room,
        `&#128203; New chore <strong>${title}</strong> assigned to <strong>${assignee.name}</strong> (${assignee.bed}) — Due ${formatDeadlineLabel(deadlineIso)}.`
    );
    persistStorage();
    showToast(`Added "${title}" for ${assignee.short} and synced to room!`);
    switchPage('dashboard');
}

function isChoreEditable(chore) {
    return Boolean(chore && !['Completed', 'Pending Verification'].includes(chore.status));
}

async function deleteChore(id) {
    const room = getActiveRoom();
    const chore = room?.chores.find(c => c.id === id);
    if (!chore || deletingChores.has(id)) return;
    if (currentUser.role !== 'Room Admin') {
        showToast('Only dorm admins can delete chores.');
        return;
    }
    if (!isChoreEditable(chore)) {
        showToast('Completed or submitted chores cannot be deleted.');
        return;
    }

    deletingChores.add(id);
    try {
        if (!await appConfirm(`Delete "${chore.title}"? This removes the chore from the shared dorm schedule. This action cannot be undone.`, 'Delete chore', 'Delete')) return;
        // Let existing local state writes finish before applying the server-authorized deletion.
        await Promise.all([...pendingRoomWrites]);
        if (activeRoomId !== room.id) return;

        const response = await postJson('/Tasks/DeleteChore', { roomId: room.id, choreId: id });
        if (!response.ok) {
            showToast(await responseMessage(response, 'Unable to delete this chore.'));
            if (await syncWithServer()) renderAll();
            return;
        }

        const data = await response.json();
        if (activeRoomId !== room.id) return;
        existingDormRooms = [data.room];
        localStorage.setItem(STORAGE_ROOMS_KEY, String(Date.now()));
        renderAll();
        evaluateBellAlarms(data.room);
        showToast('Chore deleted.');
    } catch (error) {
        showToast(error.message || 'Unable to delete this chore.');
    } finally {
        deletingChores.delete(id);
    }
}

async function copyInviteCode() {
    const room = getActiveRoom();
    if (!room) return;
    try {
        await navigator.clipboard.writeText(room.code);
        showToast(`Invite code ${room.code} copied to clipboard!`);
    } catch {
        showToast('Could not copy the code. Select the invite code and copy it manually.');
    }
}

function showToast(msg) {
    const box = document.getElementById('toastBox');
    box.textContent = msg;
    box.classList.remove('hidden');
    setTimeout(() => box.classList.add('hidden'), 3200);
}

function escapeHtml(value) {
    return String(value ?? '').replace(/[&<>"']/g, character => ({
        '&': '&amp;',
        '<': '&lt;',
        '>': '&gt;',
        '"': '&quot;',
        "'": '&#39;'
    })[character]);
}

function badgeClass(status) {
    if (status.includes('Completed') || status.includes('Approved')) return 'badge-success';
    if (status.includes('Pending')) return 'badge-warning';
    if (status.includes('Resubmission') || status.includes('Overdue')) return 'badge-danger';
    return 'badge-info';
}

function renderRotationMatrix(room) {
    const preview = getRotationPreview(room);
    const count = preview.length;
    const summary = document.getElementById('rotationSummary');
    const simulateButton = document.getElementById('simulateRotationButton');
    summary.textContent = count >= 2
        ? `${count} dormmates · ${count} cycles per full rotation. After Cycle ${count}, the schedule returns to Cycle 1.`
        : count === 1 ? 'One dormmate — no reassignment needed.' : 'Join a dorm to start rotating chores.';
    simulateButton.disabled = count < 2;
    simulateButton.title = count < 2 ? 'At least two dormmates are needed to rotate.' : '';

    document.getElementById('rotationMatrixHead').innerHTML =
        '<th scope="col">Chore</th>' +
        preview.map(({ offset, step }) =>
            `<th scope="col" class="${step === 0 ? 'rotation-current' : ''}">Cycle ${offset + 1}${step === 0 ? ' (Current)' : step === 1 ? ' (Next Week)' : ''}</th>`
        ).join('');

    const matrixBody = document.getElementById('rotationMatrixBody');
    if (count === 0 || room.chores.length === 0) {
        matrixBody.innerHTML = `<tr><td colspan="${count + 1}" class="empty-state">${count === 0
            ? 'No dormmates in this dorm yet.' : 'No rotational chores yet. Add a chore to view the full rotation.'}</td></tr>`;
        return;
    }

    matrixBody.innerHTML = room.chores.map((chore, idx) => {
        const assignments = preview.map(({ offset, step }) => {
            const mate = getChoreAssignee(room, chore, idx, offset);
            const label = `${escapeHtml(mate.short)} (${escapeHtml(mate.bed)})`;
            return step === 0 ? `<td class="rotation-current"><span class="badge badge-info">${label}</span></td>` : `<td>${label}</td>`;
        });
        return `<tr><td><strong>${escapeHtml(chore.title)}</strong></td>${assignments.join('')}</tr>`;
    }).join('');
}

function renderAll() {
    const room = getActiveRoom();
    if (!room) return;
    const { roommates, chores, verificationQueue, historyLogs } = room;
    document.getElementById('headerCycleLabel').textContent = `↻ Rotation: ${getCycleLabel(room)}`;
    document.getElementById('settingsAccountEmail').textContent = currentUser.email;
    document.getElementById('settingsAccountRole').textContent = currentUser.role === 'Room Admin' ? 'Dorm Admin' : 'Dormmate';
    const majorityNeeded = getMajorityRequired(room);

    renderNotifications();
    renderSharedAreasDropdown();
    document.getElementById('verifyBadge').textContent = verificationQueue.length;
    document.getElementById('headerRoomTitle').textContent = `${room.hall} · Dorm ${room.room} (${roommates.length} ${roommates.length === 1 ? 'Dormmate' : 'Dormmates'})`;

    const eligibleVoters = getEligibleVotersCount(room);
    document.getElementById('dashMajorityRule').textContent = `${majorityNeeded} of ${eligibleVoters} Dormmates`;
    document.getElementById('dashSwapSequence').textContent = roommates.length > 0 ? roommates.map(r => r.short).join(' → ') : 'No dormmates have joined yet';
    document.getElementById('rotationSequenceBadges').innerHTML = roommates.length > 0
        ? roommates.map((r, i) => `<span class="badge badge-info">${i + 1}. ${r.short} (${r.bed})</span>`).join('')
        : '<span style="font-size:0.85rem;color:var(--text-muted);">No dormmates in rotation.</span>';

    const completedCount = chores.filter(c => c.status === 'Completed').length;
    const totalCount = chores.length;
    const pct = totalCount === 0 ? 0 : Math.round((completedCount / totalCount) * 100);
    document.getElementById('dashCompletionRate').textContent = `${pct}% Done`;
    document.getElementById('dashCompletionSub').textContent = `${completedCount} / ${totalCount} chores majority-approved`;
    document.getElementById('dashCycleTitle').textContent = getCycleLabel(room);

    const dashBody = document.getElementById('dashboardChoreTable');
    const myBody = document.getElementById('myTasksTable');
    const proofSelect = document.getElementById('proofTaskSelect');

    let myPending = 0;

    if (chores.length === 0) {
        dashBody.innerHTML = `<tr><td colspan="5" class="empty-state">No dorm chores created yet. Click <strong>"+ Add Dorm Chore"</strong> to create your first task.</td></tr>`;
        myBody.innerHTML = `<tr><td colspan="4" class="empty-state">No tasks assigned yet. Add a chore to start rotating duties.</td></tr>`;
        proofSelect.innerHTML = `<option value="">-- No active chores available --</option>`;
    } else {
        dashBody.innerHTML = '';
        myBody.innerHTML = '';
        proofSelect.innerHTML = '';

        chores.forEach((c, idx) => {
            const assignee = getChoreAssignee(room, c, idx);
            const isMine = normalizeBedLabel(assignee.bed).toLowerCase() === normalizeBedLabel(currentUser.bed).toLowerCase() ||
                (assignee.email && currentUser.email && assignee.email.toLowerCase() === currentUser.email.toLowerCase());

            dashBody.innerHTML += `
                <tr>
                    <td><strong>${c.title}</strong><div style="font-size:0.75rem;color:var(--text-muted);">${c.area}</div></td>
                    <td>${assignee.short} (${assignee.bed})</td>
                    <td>${formatDeadlineLabel(c.deadlineIso)}</td>
                    <td data-timer-chore-id="${c.id}">${formatRemainingTime(c.deadlineIso, c.status, c.completedAt)}</td>
                    <td><span class="badge ${badgeClass(c.status)}">${c.status}</span></td>
                </tr>`;

            if (isMine) {
                if (c.status !== 'Completed') myPending++;
                myBody.innerHTML += `
                    <tr>
                        <td><strong>${c.title}</strong><div style="font-size:0.75rem;color:var(--text-muted);">${c.area}</div></td>
                        <td>${formatDeadlineLabel(c.deadlineIso)}</td>
                        <td data-timer-chore-id="${c.id}">${formatRemainingTime(c.deadlineIso, c.status, c.completedAt)}</td>
                        <td><span class="badge ${badgeClass(c.status)}">${c.status}</span></td>
                    </tr>`;

                if (isChoreEditable(c)) {
                    proofSelect.innerHTML += `<option value="${c.id}">${c.title} (Due ${formatDeadlineLabel(c.deadlineIso)})</option>`;
                }
            }
        });

        if (myBody.innerHTML === '') {
            myBody.innerHTML = `<tr><td colspan="4" class="empty-state">No tasks assigned to ${currentUser.name} (${currentUser.bed}) right now.</td></tr>`;
        }
        if (proofSelect.innerHTML === '') {
            proofSelect.innerHTML = `<option value="">-- No uncompleted tasks assigned to you --</option>`;
        }
    }

    document.getElementById('myTaskBadge').textContent = myPending;
    document.getElementById('dashPendingCount').textContent = `${myPending} ${myPending === 1 ? 'Chore' : 'Chores'}`;
    document.getElementById('dashPendingSub').textContent = myPending > 0 ? `Assigned to ${currentUser.short} (${currentUser.bed})` : 'No active chores assigned';

    renderRotationMatrix(room);

    const manageTable = document.getElementById('choresManageTable');
    if (chores.length === 0) {
        manageTable.innerHTML = `<tr><td colspan="6" class="empty-state">Your dorm chores list is empty. Click <strong>"+ Add Dorm Chore"</strong> above.</td></tr>`;
    } else {
        manageTable.innerHTML = chores.map((c, idx) => {
            const assignee = getChoreAssignee(room, c, idx);
            return `<tr>
                <td><strong>${c.title}</strong></td>
                <td><span class="badge badge-info">${c.area}</span></td>
                <td>${assignee.short} (${assignee.bed})</td>
                <td>${formatDeadlineLabel(c.deadlineIso)}</td>
                <td data-timer-chore-id="${c.id}">${formatRemainingTime(c.deadlineIso, c.status, c.completedAt)}</td>
                <td>${isChoreEditable(c)
                    ? `<div class="chore-actions"><button type="button" class="btn-outline" onclick="editChore(${c.id})">Edit</button>${currentUser.role === 'Room Admin' ? `<button type="button" class="btn-danger-outline" onclick="deleteChore(${c.id})">Delete</button>` : ''}</div>`
                    : `<span class="badge ${badgeClass(c.status)}">${escapeHtml(c.status)}</span>`}</td>
            </tr>`;
        }).join('');
    }

    const qList = document.getElementById('verifyQueueList');
    const detail = document.getElementById('verifyDetailPanel');
    if (verificationQueue.length === 0) {
        qList.innerHTML = '<p style="color: var(--text-muted); font-size: 0.9rem;">No photo submissions waiting for majority vote.</p>';
        detail.innerHTML = '<div style="text-align: center; padding: 3rem 1rem; color: var(--text-muted);">No pending submissions to vote on.</div>';
    } else {
        if (selectedVerifyIdx >= verificationQueue.length) selectedVerifyIdx = 0;

        qList.innerHTML = verificationQueue.map((item, i) => `
            <div onclick="selectedVerifyIdx=${i}; renderAll();" style="padding: 1rem; border: ${i === selectedVerifyIdx ? '2px solid var(--primary)' : '1px solid var(--border-color)'}; border-radius: 10px; cursor: pointer;">
                <div style="display: flex; justify-content: space-between; align-items: center;">
                    <strong>${item.chore}</strong>
                    <span class="badge badge-warning">${item.approvals.length}/${majorityNeeded} Approvals</span>
                </div>
                <div style="font-size: 0.85rem; color: var(--text-muted); margin-top: 0.25rem;">Submitted by ${item.submitter} &bull; ${item.time}</div>
            </div>
        `).join('');

        const activeItem = verificationQueue[selectedVerifyIdx];
        const relatedChore = chores.find(c => c.id === activeItem.choreId);
        const currentVoterLabel = `${currentUser.name} (${currentUser.bed})`;
        const hasApproved = activeItem.approvals.includes(currentVoterLabel);
        const hasRejected = activeItem.rejections.includes(currentVoterLabel);
        const isSubmitter = normalizeBedLabel(activeItem.submitterBed).toLowerCase() === normalizeBedLabel(currentUser.bed).toLowerCase();

        const voterStatusChips = roommates.map(r => {
            const label = `${r.name} (${r.bed})`;
            const isDoer = normalizeBedLabel(r.bed).toLowerCase() === normalizeBedLabel(activeItem.submitterBed).toLowerCase();
            if (isDoer) {
                return `<span class="voter-pill" style="background: var(--primary-light); color: var(--primary);">&#128247; ${r.short}: Chore Doer (No Vote)</span>`;
            }
            if (activeItem.approvals.includes(label)) {
                return `<span class="voter-pill voter-approve">&#x2713; ${r.short}: Approved</span>`;
            }
            if (activeItem.rejections.includes(label)) {
                return `<span class="voter-pill voter-reject">&#x2715; ${r.short}: Rejected</span>`;
            }
            return `<span class="voter-pill voter-wait">&#x23F3; ${r.short}: Waiting</span>`;
        }).join('');

        const voteActionBlock = isSubmitter
            ? `<div style="padding: 0.75rem 1rem; background: var(--primary-light); color: var(--primary); border-radius: 10px; font-size: 0.85rem; font-weight: 600;">
                    You completed this chore, so you cannot vote on your own submission. Waiting for your other dormmates to approve.
               </div>`
            : `<div style="display: flex; gap: 0.75rem; flex-wrap: wrap;">
                    <button class="btn-success" onclick="castMajorityVote(true)">
                        ${hasApproved ? '&#x2713; You Voted Approve' : '&#x2713; Vote Approve'}
                    </button>
                    <button class="btn-danger-outline" onclick="castMajorityVote(false)">
                        ${hasRejected ? '&#x2715; You Voted Reject' : '&#x2715; Vote Reject'}
                    </button>
               </div>`;

        detail.innerHTML = `
            <div style="display: flex; justify-content: space-between; align-items: center; margin-bottom: 0.75rem; flex-wrap: wrap; gap: 0.5rem;">
                <div>
                    <h3>Majority Vote: ${activeItem.chore}</h3>
                    <div style="font-size: 0.85rem; color: var(--text-muted);">Submitted by ${activeItem.submitter}</div>
                </div>
                <div data-timer-chore-id="${activeItem.choreId}">
                    ${relatedChore ? formatRemainingTime(relatedChore.deadlineIso, relatedChore.status, relatedChore.completedAt) : ''}
                </div>
            </div>

            ${(activeItem.images || [activeItem.image]).filter(src => /^data:image\/(jpeg|png|webp);base64,[A-Za-z0-9+/=]+$/.test(src)).map(src => `<img src="${src}" alt="Chore evidence" style="width:100%;max-height:320px;object-fit:contain;">`).join('')}
            <p style="font-size: 0.9rem; margin-bottom: 0.85rem;"><strong>Dormmate Note:</strong> ${activeItem.note}</p>

            <div class="vote-card">
                <div style="display: flex; justify-content: space-between; align-items: center; margin-bottom: 0.45rem;">
                    <strong style="font-size: 0.85rem;">Majority Approval Progress (${activeItem.approvals.length} of ${majorityNeeded} required)</strong>
                    <span style="font-size: 0.78rem; color: var(--text-muted);">Eligible Voters: ${eligibleVoters} (excludes doer)</span>
                </div>
                <div style="margin-bottom: 0.35rem;">${voterStatusChips}</div>
                <div style="font-size: 0.78rem; color: var(--warning-text); margin-top: 0.35rem;">
                    Note: The deadline timer keeps running until at least <strong>${majorityNeeded} other dormmate(s)</strong> vote to approve.
                </div>
            </div>

            ${voteActionBlock}
        `;
    }

    document.getElementById('membersGrid').innerHTML = roommates.map((m, idx) => {
        const currentChore = chores.find((c, cIdx) =>
            getChoreAssignee(room, c, cIdx) === m && c.status !== 'Completed');
        const rate = m.assigned === 0 ? 0 : Math.round((m.completed / m.assigned) * 100);
        const isSelf = m.email && m.email.toLowerCase() === currentUser.email.toLowerCase();
        const canEdit = currentUser.role === 'Room Admin' || isSelf;
        const encodedEmail = encodeURIComponent(m.email || '').replace(/'/g, '%27');
        const safeName = escapeHtml(m.name);
        const safeBed = escapeHtml(m.bed);
        const safeEmail = escapeHtml(m.email || '');
        const safeRole = escapeHtml(m.role);
        const editButton = canEdit
            ? `<button class="btn-outline" style="padding: 0.35rem 0.7rem;" onclick="editDormmateBed('${encodedEmail}')">Edit</button>`
            : '';
        const leaveButton = isSelf
            ? `<button class="btn-danger-outline" style="padding: 0.35rem 0.7rem;" onclick="leaveDorm()">Leave Dorm</button>`
            : '';
        return `
            <div class="card">
                <strong>${safeName}</strong>
                <div style="font-size: 0.82rem; color: ${m.role === 'Room Admin' ? 'var(--primary)' : 'var(--text-muted)'}; font-weight: 600;">${safeBed} / ${m.role === 'Room Admin' ? 'Dorm Admin' : 'Dormmate'}</div>
                <div style="font-size: 0.78rem; color: var(--text-muted);">${safeEmail}</div>
                <p style="font-size: 0.85rem; color: var(--text-muted); margin: 0.65rem 0;">Active Task: ${currentChore ? escapeHtml(currentChore.title) : 'None'}</p>
                <div class="progress-track"><div class="progress-fill" style="width: ${rate}%;"></div></div>
                <small style="color: var(--text-muted);">Majority-approved tasks: ${m.completed} (${rate}%)</small>
                <div style="display: flex; gap: 0.5rem; margin-top: 0.75rem;">${editButton}${leaveButton}</div>
            </div>
        `;
    }).join('');

    const histBody = document.getElementById('historyTableBody');
    if (historyLogs.length === 0) {
        histBody.innerHTML = `<tr><td colspan="5" class="empty-state">No majority-approved task history logged yet.</td></tr>`;
    } else {
        histBody.innerHTML = historyLogs.map(h => `
            <tr>
                <td><strong>${h.chore}</strong></td>
                <td>${h.by}</td>
                <td><span class="badge badge-info">${h.votes || h.cycle}</span></td>
                <td>${h.date}</td>
                <td><span class="badge ${badgeClass(h.status)}">${h.status}</span></td>
            </tr>
        `).join('');
    }

    document.getElementById('fairnessBars').innerHTML = roommates.map(m => {
        const rate = m.assigned === 0 ? 0 : Math.round((m.completed / m.assigned) * 100);
        return `
            <div style="margin-bottom: 1rem;">
                <div style="display: flex; justify-content: space-between; font-size: 0.875rem;">
                    <span>${m.short} (${m.bed})</span><strong>${m.completed} approved (${rate}%)</strong>
                </div>
                <div class="progress-track"><div class="progress-fill" style="width: ${rate}%;"></div></div>
            </div>
        `;
    }).join('');
}

function validEvidenceFile(file) {
    return file && ['image/jpeg', 'image/png', 'image/webp'].includes(file.type) && file.size <= 2 * 1024 * 1024;
}

function readEvidenceFile(file) {
    return new Promise(resolve => {
        const reader = new FileReader();
        reader.onload = () => resolve(reader.result);
        reader.onerror = () => resolve(null);
        reader.onabort = () => resolve(null);
        reader.readAsDataURL(file);
    });
}

async function handleMultiplePhotos(input) {
    const generation = evidenceGeneration;
    const files = Array.from(input.files || []);
    input.value = '';
    for (const file of files) {
        if (generation !== evidenceGeneration) return;
        if (uploadedDataUrl.length >= 5) { showToast('Maximum 5 photos.'); break; }
        if (!validEvidenceFile(file)) { showToast('Choose JPG, PNG or WebP up to 2 MB each.'); continue; }
        const src = await readEvidenceFile(file);
        if (generation !== evidenceGeneration) return;
        if (src) setEvidencePreview(src, file.name);
        else showToast('Could not read the selected photo.');
    }
}

async function handleChangedPhoto(input) {
    const request = pendingPhotoChange;
    const file = input.files?.[0];
    input.value = '';
    pendingPhotoChange = null;
    if (!request || !file) return; // cancelling the picker keeps the original
    if (!validEvidenceFile(file)) {
        showToast('Choose JPG, PNG or WebP up to 2 MB. The original photo was kept.');
        return;
    }
    const src = await readEvidenceFile(file);
    if (request.generation !== evidenceGeneration || request.revision !== evidenceRevision ||
        uploadedDataUrl[request.index] !== request.source) return;
    if (!validEvidenceDataUrl(src)) {
        showToast('Could not replace this photo. The original photo was kept.');
        return;
    }
    uploadedDataUrl[request.index] = src;
    evidenceRevision++;
    renderEvidencePreview();
}

function resetPasswordFlow() {
    document.getElementById('resetDialog').querySelector('form').reset();
    document.getElementById('resetEmail').value = currentUser.email || document.getElementById('loginEmail').value;
    const status = document.getElementById('resetDialogError');
    status.textContent = '';
    status.classList.remove('success');
    document.getElementById('resetDialog').showModal();
}
async function sendResetCode() {
    const email = document.getElementById('resetEmail');
    if (!email.reportValidity()) return;
    const result = document.getElementById('resetDialogError');
    const button = document.querySelector('#resetDialog button[onclick="sendResetCode()"]');
    button.disabled = true;
    result.classList.remove('success');
    try {
        const response = await postJson('/Account/RequestReset', { email: email.value.trim() });
        result.textContent = await responseMessage(response, 'Check your email for the reset code.');
        result.classList.toggle('success', response.ok);
    } catch (error) { result.textContent = error.message; }
    finally { button.disabled = false; }
}
async function submitReset(event) {
    event.preventDefault();
    const result = document.getElementById('resetDialogError');
    result.classList.remove('success');
    const code = document.getElementById('resetCode').value.trim();
    if (!/^[0-9]{6}$/.test(code)) { result.textContent = 'Enter exactly 6 digits.'; return; }
    const password = document.getElementById('resetPassword').value;
    if (password !== document.getElementById('resetConfirm').value) { result.textContent = 'Passwords do not match.'; return; }
    const button = event.currentTarget.querySelector('[type=submit]'); button.disabled = true;
    try {
        const response = await postJson('/Account/ResetPassword', { email: document.getElementById('resetEmail').value.trim(), code, password });
        result.textContent = await responseMessage(response, 'Password reset successfully.');
        if (response.ok) { document.getElementById('resetDialog').close(); showToast('Password reset successfully. Sign in with your new password.'); setTimeout(() => location.assign('/'), 1200); }
    } catch (error) { result.textContent = error.message; } finally { button.disabled = false; }
}
let editingChoreId;
function editChore(id) {
    const room = getActiveRoom(); const chore = room?.chores.find(c => c.id === id); if (!chore) return;
    if (['Completed', 'Pending Verification'].includes(chore.status)) { showToast('Completed or submitted chores cannot be edited.'); return; }
    editingChoreId = id;
    document.getElementById('editChoreTitle').value = chore.title;
    document.getElementById('editChoreArea').value = chore.area;
    const select = document.getElementById('editChoreAssignee'); select.replaceChildren();
    room.roommates.forEach(m => select.add(new Option(`${m.name} (${m.bed})`, m.email)));
    select.value = getChoreAssignee(room, chore, room.chores.indexOf(chore)).email;
    document.getElementById('editChoreTime').value = new Date(chore.deadlineIso).toTimeString().slice(0, 5);
    document.getElementById('editChoreFreq').value = chore.freq;
    document.getElementById('choreDialogError').textContent = '';
    document.getElementById('choreDialog').showModal();
}
function saveChoreEdit(event) {
    event.preventDefault();
    const room = getActiveRoom(); const chore = room?.chores.find(c => c.id === editingChoreId);
    const error = document.getElementById('choreDialogError');
    if (!chore || ['Completed', 'Pending Verification'].includes(chore.status)) { error.textContent = 'This chore can no longer be edited.'; return; }
    const title = document.getElementById('editChoreTitle').value.trim(), area = document.getElementById('editChoreArea').value.trim();
    const index = room.roommates.findIndex(m => m.email === document.getElementById('editChoreAssignee').value);
    const time = document.getElementById('editChoreTime').value, freq = document.getElementById('editChoreFreq').value;
    if (!title || !area || index < 0 || !time) { error.textContent = 'Complete all fields.'; return; }
    Object.assign(chore, { title, area, assignedIndex: getAssignmentBaseIndex(room, index), deadlineIso: buildTodayDeadlineIso(time), freq });
    persistStorage(); renderAll(); document.getElementById('choreDialog').close(); showToast('Chore updated.');
}

function appConfirm(message, title = 'Confirm action', action = 'Continue') {
    const dialog = document.getElementById('appConfirmDialog');
    if (dialog.open) return Promise.resolve(false);
    document.getElementById('appConfirmTitle').textContent = title;
    document.getElementById('appConfirmMessage').textContent = message;
    const confirmButton = document.getElementById('appConfirmButton');
    confirmButton.textContent = action;
    confirmButton.className = action === 'Delete' ? 'btn-danger-solid' : 'btn-primary';
    dialog.returnValue = 'cancel';
    return new Promise(resolve => {
        dialog.addEventListener('close', () => resolve(dialog.returnValue === 'yes'), { once: true });
        dialog.showModal();
    });
}
