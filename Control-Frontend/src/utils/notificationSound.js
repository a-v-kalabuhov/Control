import { ref } from 'vue'

const STORAGE_KEY = 'notification_sound_id'
// Касание даёт браузеру право на звук только на pointerup, мышь — уже на pointerdown
const UNLOCK_EVENTS = ['pointerdown', 'pointerup']
const TONES = [{ frequency: 880, delay: 0 }, { frequency: 1175, delay: 0.18 }]
const TONE_SECONDS = 0.15

// Браузер может отказать в самом создании контекста: тогда уведомления работают без звука
function createContext(AudioContextClass) {
  if (!AudioContextClass) return null
  try {
    return new AudioContextClass()
  } catch {
    return null
  }
}

export function createNotificationSound({
  AudioContextClass = window.AudioContext || window.webkitAudioContext,
  storage = localStorage
} = {}) {
  const context = createContext(AudioContextClass)
  const needsUnlock = ref(false)

  const sync = () => { needsUnlock.value = !!context && context.state !== 'running' }

  async function unlock() {
    if (!context || context.state === 'running') return
    try {
      await context.resume()
    } catch {
      // Браузер не разрешил — полоска остаётся до следующего касания
    }
    sync()
  }

  // maxRowId общий для вкладок: прозвучавшее в одной не повторяется в другой
  function play(maxRowId) {
    if (context?.state !== 'running') return
    if (maxRowId <= Number(storage.getItem(STORAGE_KEY))) return
    storage.setItem(STORAGE_KEY, String(maxRowId))

    for (const { frequency, delay } of TONES) {
      const start = context.currentTime + delay
      const oscillator = context.createOscillator()
      const gain = context.createGain()
      oscillator.frequency.value = frequency
      gain.gain.setValueAtTime(0.3, start)
      gain.gain.exponentialRampToValueAtTime(0.001, start + TONE_SECONDS)
      oscillator.connect(gain).connect(context.destination)
      oscillator.start(start)
      oscillator.stop(start + TONE_SECONDS)
    }
  }

  function dispose() {
    UNLOCK_EVENTS.forEach(type => document.removeEventListener(type, unlock))
    context?.close()
  }

  if (context) {
    // Планшет может снова усыпить звук (блокировка экрана) — полоска возвращается
    context.onstatechange = sync
    UNLOCK_EVENTS.forEach(type => document.addEventListener(type, unlock))
    sync()
  }

  return { needsUnlock, unlock, play, dispose }
}
