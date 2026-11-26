import { computed, onScopeDispose, ref, shallowRef } from 'vue'
import { ApiError } from '../../../api/httpClient'
import { reportJobActive, reportJobsService, requestKey, type ExportJobKind, type FileJobKind, type ReportJob } from './reportJobsService'

interface SavedRequest { requestKey: string; signature: string; jobId?: string }
export function isJobAbort(error: unknown) { return error instanceof Error && error.name === 'AbortError' }

/** Persists only identifiers, never the uploaded contents. Leaving the view
 * stops observation; cancelling the server job is a separate explicit action. */
export function useReportJob(flow: string) {
  const storageKey = `portal-report-job:${flow}`
  const job = shallowRef<ReportJob | null>(null), working = ref(false)
  const busy = computed(() => working.value || reportJobActive(job.value))
  let controller: AbortController | undefined, disposed = false, sequence = 0
  let active: Promise<ReportJob | null> | undefined
  function read(): SavedRequest | null {
    try {
      const value = JSON.parse(sessionStorage.getItem(storageKey) ?? 'null') as SavedRequest | null
      return value && typeof value.requestKey === 'string' && typeof value.signature === 'string' ? value : null
    } catch { return null }
  }
  function store(value: SavedRequest | null) {
    try { if (value) sessionStorage.setItem(storageKey, JSON.stringify(value)); else sessionStorage.removeItem(storageKey) } catch { /* Browser storage may be disabled. */ }
  }
  function ensureCurrent(signal: AbortSignal) { if (disposed || signal.aborted) throw new DOMException('Observación detenida', 'AbortError') }
  function pause(signal: AbortSignal) {
    return new Promise<void>((resolve, reject) => {
      const abort = () => { clearTimeout(timer); reject(new DOMException('Observación detenida', 'AbortError')) }
      const timer = setTimeout(() => { signal.removeEventListener('abort', abort); resolve() }, 1500)
      if (signal.aborted) abort(); else signal.addEventListener('abort', abort, { once: true })
    })
  }
  async function observe(initial: ReportJob, saved: SavedRequest, signal: AbortSignal) {
    ensureCurrent(signal)
    let value = initial
    store({ ...saved, jobId: value.id }); job.value = value
    while (reportJobActive(value)) {
      await pause(signal); ensureCurrent(signal)
      value = await reportJobsService.get(value.id, signal); ensureCurrent(signal); job.value = value
    }
    store(null)
    if (value.status === 'Failed') throw new Error(value.error || 'El proceso no pudo completarse. Puedes volver a intentarlo.')
    return value
  }
  function execute(action: (signal: AbortSignal) => Promise<ReportJob | null>) {
    if (active) return active
    controller?.abort(); controller = new AbortController()
    const signal = controller.signal, ticket = ++sequence
    working.value = true
    active = action(signal).finally(() => { if (ticket === sequence) { working.value = false; active = undefined } })
    return active
  }
  function savedRequest(signature: string) {
    const saved = read()
    if (saved?.signature === signature) return saved
    const value = { signature, requestKey: requestKey() }; store(value); return value
  }
  async function existing(saved: SavedRequest, signal: AbortSignal) {
    try { return saved.jobId ? await reportJobsService.get(saved.jobId, signal) : await reportJobsService.byRequest(saved.requestKey, signal) }
    catch (error) { if (error instanceof ApiError && error.status === 404) return null; throw error }
  }
  function runFile(kind: FileJobKind, file: File) {
    return execute(async signal => {
      const saved = savedRequest(JSON.stringify([kind, file.name, file.size, file.lastModified]))
      const accepted = await existing(saved, signal)
      ensureCurrent(signal)
      const value = accepted ?? await reportJobsService.file(kind, file, saved.requestKey)
      return observe(value, saved, signal)
    })
  }
  function runExport(kind: ExportJobKind, reportId?: string, version?: number) {
    return execute(async signal => {
      const saved = savedRequest(JSON.stringify([kind, reportId, version]))
      const accepted = await existing(saved, signal)
      ensureCurrent(signal)
      const value = accepted ?? await reportJobsService.export(kind, saved.requestKey, reportId, version)
      return observe(value, saved, signal)
    })
  }
  function applyTrafico(batchId: string, version: number) {
    return execute(async signal => {
      const saved = savedRequest(JSON.stringify(['trafico-apply', batchId, version]))
      const accepted = await existing(saved, signal)
      ensureCurrent(signal)
      const value = accepted ?? await reportJobsService.applyTrafico(batchId, version, saved.requestKey)
      return observe(value, saved, signal)
    })
  }
  function resume() {
    return execute(async signal => {
      const saved = read(); if (!saved) return null
      const value = await existing(saved, signal)
      return value ? observe(value, saved, signal) : null
    })
  }
  function prepareControl(selection: { rmfcIds: string[]; monthlyIds: string[] }) {
    return execute(async signal => {
      const saved = savedRequest(JSON.stringify(['control-prepare', selection]))
      const accepted = await existing(saved, signal); ensureCurrent(signal)
      return observe(accepted ?? await reportJobsService.prepareControl(selection, saved.requestKey), saved, signal)
    })
  }
  function applyControl(id: string, version: number) {
    return execute(async signal => {
      const saved = savedRequest(JSON.stringify(['control-apply', id, version]))
      const accepted = await existing(saved, signal); ensureCurrent(signal)
      return observe(accepted ?? await reportJobsService.applyControl(id, version, saved.requestKey), saved, signal)
    })
  }
  async function cancel() {
    if (!job.value || !reportJobActive(job.value)) return
    sequence++; controller?.abort(); active = undefined; working.value = true
    try { job.value = await reportJobsService.cancel(job.value.id); if (!reportJobActive(job.value)) store(null) }
    finally { working.value = false }
  }
  onScopeDispose(() => { disposed = true; sequence++; controller?.abort() })
  return { job, working, busy, runFile, runExport, applyTrafico, prepareControl, applyControl, resume, cancel }
}
