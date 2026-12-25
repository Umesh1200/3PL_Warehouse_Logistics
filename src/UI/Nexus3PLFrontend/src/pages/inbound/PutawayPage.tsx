import React, { useState, useEffect, useCallback, useRef } from 'react';
import { useFacility } from '../../context/FacilityContext';
import { useAuth } from '../../context/AuthContext';
import { putawayApi } from '../../services/putawayApi';
import { AppIcon } from '../../components/common/AppIcon';
import { formatTime } from '../../utils/formatters';
import {
  PutawayTaskDto,
  PutawayTaskStatus,
  PutawayPriority,
  ConfirmPutawayTaskRequest,
  ReportExceptionRequest,
  GeneratePutawayTasksRequest,
  GetPutawayTasksQuery,
} from '../../types/inbound';
import '../../styles/warehouse-ops.css';

export const PutawayPage: React.FC = () => {
  const { activeFacility } = useFacility();
  const { hasPermission, user, isLoading: isAuthLoading } = useAuth();
  const canManage = hasPermission('inbound:putaway:manage');
  const canExecute = hasPermission('inbound:putaway:execute');
  const canViewQueue = hasPermission('inbound:view');

  // Execution-only operators default directly to RF mode once auth is resolved
  const [activeTab, setActiveTab] = useState<'queue' | 'rf'>('queue');
  const tabInitializedRef = useRef<boolean>(false);

  useEffect(() => {
    if (!isAuthLoading && !tabInitializedRef.current) {
      if (!canViewQueue && canExecute) {
        tabInitializedRef.current = true;
        setActiveTab('rf');
      }
    }
  }, [isAuthLoading, canViewQueue, canExecute]);

  // Task Queue state
  const [tasks, setTasks] = useState<PutawayTaskDto[]>([]);
  const [totalTasks, setTotalTasks] = useState(0);
  const [loadingTasks, setLoadingTasks] = useState(true);
  const [taskFilter, setTaskFilter] = useState<string>('all');
  const [searchTerm, setSearchTerm] = useState('');
  const [page] = useState(1);
  const pageSize = 10;

  // RF Next Task state
  const [nextTask, setNextTask] = useState<PutawayTaskDto | null>(null);
  const [loadingNext, setLoadingNext] = useState(false);
  const [rfError, setRfError] = useState<string | null>(null);

  // Dual-scan inputs
  const [scannedLpn, setScannedLpn] = useState('');
  const [scannedLocationBarcode, setScannedLocationBarcode] = useState('');
  const [allowOverride, setAllowOverride] = useState(false);

  // Modals & form guards
  const [showExceptionModal, setShowExceptionModal] = useState(false);
  const [exceptionReason, setExceptionReason] = useState('Obstructed Aisle');
  const [autoReRoute, setAutoReRoute] = useState(true);

  const [isGenerating, setIsGenerating] = useState(false);
  const [isConfirming, setIsConfirming] = useState(false);
  const [isReportingException, setIsReportingException] = useState(false);

  // Single-flight ref guards
  const inFlightConfirmRef = useRef(false);
  const inFlightGenerateRef = useRef(false);

  // Focus ref for RF barcode scanner input
  const scanLpnInputRef = useRef<HTMLInputElement>(null);
  const exceptionModalRef = useRef<HTMLDivElement>(null);

  const [feedback, setFeedback] = useState<{ type: 'success' | 'error'; message: string } | null>(null);
  const [error, setError] = useState<string | null>(null);

  const loadTasks = useCallback(
    async (signal?: AbortSignal) => {
      if (!activeFacility || !canViewQueue) return;
      try {
        setLoadingTasks(true);
        setError(null);
        const query: GetPutawayTasksQuery = {
          facilityId: activeFacility.id,
          status: taskFilter !== 'all' ? (taskFilter as PutawayTaskStatus) : undefined,
          searchTerm: searchTerm.trim() || undefined,
          pageNumber: page,
          pageSize,
        };
        const res = await putawayApi.getTasks(query, signal);
        setTasks(res.items);
        setTotalTasks(res.totalCount);
      } catch (err: any) {
        if (err.name !== 'AbortError') {
          setError(err.message || 'Failed to load putaway tasks');
        }
      } finally {
        setLoadingTasks(false);
      }
    },
    [activeFacility, canViewQueue, taskFilter, searchTerm, page]
  );

  const loadNextTask = useCallback(
    async (signal?: AbortSignal) => {
      if (!activeFacility || !canExecute) return;
      try {
        setLoadingNext(true);
        setRfError(null);
        const task = await putawayApi.getNextTask(activeFacility.id, user?.userId, signal);
        if (task && (!task.id || !task.sku || !task.sourceLocationCode || !task.suggestedLocationCode)) {
          throw new Error('Received malformed task response from server.');
        }
        setNextTask(task || null);
        // Clear scan inputs when next task changes
        setScannedLpn('');
        setScannedLocationBarcode('');
        setAllowOverride(false);
      } catch (err: any) {
        if (err.name !== 'AbortError') {
          setRfError(err.message || 'Failed to load next putaway task');
          setNextTask(null);
        }
      } finally {
        setLoadingNext(false);
      }
    },
    [activeFacility, canExecute, user?.userId]
  );

  useEffect(() => {
    if (isAuthLoading) return;
    const ctrl = new AbortController();
    if (activeTab === 'queue' && canViewQueue) {
      loadTasks(ctrl.signal);
    } else if (activeTab === 'rf' && canExecute) {
      loadNextTask(ctrl.signal);
    }
    return () => ctrl.abort();
  }, [isAuthLoading, activeTab, canViewQueue, canExecute, loadTasks, loadNextTask]);

  // Predictable focus restoration to LPN input when task is loaded
  useEffect(() => {
    if (activeTab === 'rf' && nextTask && canExecute) {
      const timer = setTimeout(() => {
        scanLpnInputRef.current?.focus();
      }, 100);
      return () => clearTimeout(timer);
    }
  }, [activeTab, nextTask?.id, canExecute]);

  // Modal keyboard trapping and Escape key dismissal
  useEffect(() => {
    if (!showExceptionModal || !exceptionModalRef.current) return;

    const handleKeyDown = (e: KeyboardEvent) => {
      if (e.key === 'Escape') {
        setShowExceptionModal(false);
        return;
      }

      if (e.key === 'Tab' && exceptionModalRef.current) {
        const focusable = exceptionModalRef.current.querySelectorAll<HTMLElement>(
          'button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])'
        );
        if (focusable.length === 0) return;

        const first = focusable[0];
        const last = focusable[focusable.length - 1];

        if (e.shiftKey) {
          if (document.activeElement === first) {
            e.preventDefault();
            last.focus();
          }
        } else {
          if (document.activeElement === last) {
            e.preventDefault();
            first.focus();
          }
        }
      }
    };

    window.addEventListener('keydown', handleKeyDown);
    return () => window.removeEventListener('keydown', handleKeyDown);
  }, [showExceptionModal]);

  const handleGenerateTasks = async () => {
    if (!activeFacility || isGenerating || inFlightGenerateRef.current || !canManage) return;

    try {
      inFlightGenerateRef.current = true;
      setIsGenerating(true);
      setFeedback(null);
      const req: GeneratePutawayTasksRequest = {
        facilityId: activeFacility.id,
      };
      const generated = await putawayApi.generateTasks(req);
      setFeedback({
        type: 'success',
        message: `Successfully generated ${generated.length} directed putaway task(s) from transient staging!`,
      });
      if (canViewQueue) {
        await loadTasks();
      }
      if (canExecute && !nextTask) {
        await loadNextTask();
      }
    } catch (err: any) {
      setFeedback({ type: 'error', message: err.message || 'Failed to generate directed putaway tasks' });
    } finally {
      inFlightGenerateRef.current = false;
      setIsGenerating(false);
    }
  };

  const handleConfirmPutaway = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!nextTask || isConfirming || inFlightConfirmRef.current || !canExecute) return;

    if (!scannedLpn.trim()) {
      setFeedback({ type: 'error', message: 'Scan or enter container/pallet LPN barcode.' });
      scanLpnInputRef.current?.focus();
      return;
    }
    if (!scannedLocationBarcode.trim()) {
      setFeedback({ type: 'error', message: 'Scan or enter target location bin barcode.' });
      return;
    }

    try {
      inFlightConfirmRef.current = true;
      setIsConfirming(true);
      setFeedback(null);
      const req: ConfirmPutawayTaskRequest = {
        scannedLpn: scannedLpn.trim(),
        scannedLocationBarcode: scannedLocationBarcode.trim(),
        allowOverride,
      };

      const result = await putawayApi.confirmTask(nextTask.id, req);

      // Device vibration feedback when supported and available
      if (typeof window !== 'undefined' && 'vibrate' in navigator) {
        try {
          navigator.vibrate([100, 50, 100]);
        } catch (_) {
          // Device policy or unsupported hardware - ignore safely
        }
      }

      setFeedback({
        type: 'success',
        message: `Putaway confirmed! LPN ${result.lpnCode} relocated from ${result.sourceLocationCode} into ${result.actualLocationCode || result.suggestedLocationCode}.`,
      });

      // Fetch next pending task
      await loadNextTask();
    } catch (err: any) {
      setFeedback({ type: 'error', message: err.message || 'Putaway verification failed' });
    } finally {
      inFlightConfirmRef.current = false;
      setIsConfirming(false);
    }
  };

  const handleReportException = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!nextTask || isReportingException || !canExecute) return;

    try {
      setIsReportingException(true);
      setFeedback(null);
      const req: ReportExceptionRequest = {
        exceptionReason,
        autoReRoute,
      };

      await putawayApi.reportException(nextTask.id, req);
      setShowExceptionModal(false);
      setFeedback({
        type: 'success',
        message: `Exception reported on task ${nextTask.id}. Task dynamically re-routed.`,
      });
      await loadNextTask();
    } catch (err: any) {
      setFeedback({ type: 'error', message: err.message || 'Failed to report exception' });
    } finally {
      setIsReportingException(false);
    }
  };

  const getPriorityBadge = (priority: PutawayPriority) => {
    switch (priority) {
      case PutawayPriority.Expedite:
        return <span className="priority-pill expedite">Expedite</span>;
      case PutawayPriority.High:
        return <span className="priority-pill high">High</span>;
      case PutawayPriority.Normal:
      default:
        return <span className="priority-pill normal">Normal</span>;
    }
  };

  const getStatusBadge = (status: PutawayTaskStatus) => {
    switch (status) {
      case PutawayTaskStatus.Pending:
        return <span className="status-badge badge-started">Pending</span>;
      case PutawayTaskStatus.Assigned:
        return <span className="status-badge badge-inprogress">Assigned</span>;
      case PutawayTaskStatus.InTransit:
        return <span className="status-badge badge-inprogress">In Transit</span>;
      case PutawayTaskStatus.Completed:
        return <span className="status-badge badge-completed">Completed</span>;
      case PutawayTaskStatus.ExceptionHold:
        return <span className="status-badge badge-flagged">Hold</span>;
      case PutawayTaskStatus.ReRouted:
        return <span className="status-badge badge-started">Re-Routed</span>;
      case PutawayTaskStatus.Cancelled:
        return <span className="status-badge badge-cancelled">Cancelled</span>;
      default:
        return <span className="status-badge">Unknown</span>;
    }
  };

  return (
    <div className="putaway-page-container" role="region" aria-label="Directed Putaway Operations">
      <div className="ops-page-header">
        <div className="ops-page-header-text">
          <div className="ops-header-icon-title">
            <span className="ops-header-icon-pill" aria-hidden="true">
              <AppIcon name="ArrowDownRight" size="md" color="primary" />
            </span>
            <h2 className="ops-page-title">Directed Putaway &amp; Storage Relocation</h2>
          </div>
          <p className="ops-page-subtitle">
            RF Dual-Scan Verification &bull; {activeFacility ? `${activeFacility.name} (${activeFacility.facilityCode})` : 'No Facility'}
          </p>
        </div>

        <div className="ops-header-actions">
          {canManage && (
            <button
              type="button"
              className="btn btn-primary btn-action-lg"
              disabled={isGenerating}
              onClick={handleGenerateTasks}
              data-testid="generate-tasks-btn"
            >
              <AppIcon name="Sparkles" size="sm" />
              <span>{isGenerating ? 'Generating Tasks...' : 'Generate Directed Tasks'}</span>
            </button>
          )}
        </div>
      </div>

      {feedback && (
        <div className={`alert-banner ${feedback.type}`} role="alert" data-testid="putaway-feedback">
          <div className="alert-content">
            <AppIcon
              name={feedback.type === 'success' ? 'CheckCircle2' : 'AlertCircle'}
              size="md"
              color={feedback.type === 'success' ? 'success' : 'danger'}
            />
            <span>{feedback.message}</span>
          </div>
          <button
            type="button"
            className="alert-close"
            onClick={() => setFeedback(null)}
            aria-label="Dismiss alert"
          >
            <AppIcon name="X" size="sm" />
          </button>
        </div>
      )}

      {error && (
        <div className="alert-banner error" role="alert">
          <div className="alert-content">
            <AppIcon name="AlertTriangle" size="md" color="danger" />
            <span>{error}</span>
          </div>
        </div>
      )}

      {/* VIEW SELECTOR TABS */}
      <div className="ops-tab-bar" role="tablist" aria-label="Putaway workspace views">
        {canViewQueue && (
          <button
            type="button"
            role="tab"
            aria-selected={activeTab === 'queue'}
            className={`ops-tab-btn ${activeTab === 'queue' ? 'active' : ''}`}
            onClick={() => setActiveTab('queue')}
            data-testid="tab-queue"
          >
            <AppIcon name="Boxes" size="sm" />
            <span>Putaway Task Queue ({totalTasks})</span>
          </button>
        )}
        {canExecute && (
          <button
            type="button"
            role="tab"
            aria-selected={activeTab === 'rf'}
            className={`ops-tab-btn ${activeTab === 'rf' ? 'active' : ''}`}
            onClick={() => setActiveTab('rf')}
            data-testid="tab-rf"
          >
            <AppIcon name="Barcode" size="sm" />
            <span>RF Mobile Execution {nextTask ? '• (Task Pending)' : ''}</span>
          </button>
        )}
      </div>

      {/* MANAGE-ONLY WORKSTATION (Fix for Requirement D: when user has canManage only) */}
      {canManage && !canViewQueue && !canExecute && (
        <div className="card putaway-management-workstation" data-testid="putaway-manage-workstation">
          <div className="manage-workstation-header">
            <div className="manage-icon-badge">
              <AppIcon name="Sliders" size="lg" color="primary" />
            </div>
            <div>
              <h2 className="manage-workstation-title">Putaway Task Management Workstation</h2>
              <p className="manage-workstation-desc">
                Supervise and generate directed putaway tasks for transient dock staging inventory across{' '}
                <strong>{activeFacility?.name || 'this facility'}</strong>.
              </p>
            </div>
          </div>

          <div className="manage-workstation-body">
            <div className="manage-action-card">
              <div className="manage-action-info">
                <h3 className="manage-box-title">Directed Task Slotting Generation</h3>
                <p className="manage-box-desc">
                  Scans all active staging lanes and calculates optimal destination storage locations based on turnover velocity, item dimensions, and warehouse storage zones.
                </p>
              </div>
              <button
                type="button"
                className="btn btn-primary btn-action-lg btn-generate-manage"
                disabled={isGenerating}
                onClick={handleGenerateTasks}
                data-testid="generate-tasks-btn-manage-workstation"
              >
                <AppIcon name="Sparkles" size="md" />
                <span>{isGenerating ? 'Generating Tasks...' : 'Generate Directed Tasks'}</span>
              </button>
            </div>

            <div className="manage-perm-note">
              <AppIcon name="Info" size="sm" color="primary" />
              <span>
                Task queue inspection requires <code>inbound:view</code> permission. Handheld RF mobile execution requires <code>inbound:putaway:execute</code> permission.
              </span>
            </div>
          </div>
        </div>
      )}

      {/* ACCESS RESTRICTION BANNER ONLY IF USER HAS NEITHER CAN_EXECUTE, CAN_VIEW_QUEUE, NOR CAN_MANAGE */}
      {!canExecute && !canViewQueue && !canManage && (
        <div className="card authorization-required-card">
          <AppIcon name="Lock" size="lg" color="muted" />
          <h3 className="auth-card-title">Directed Putaway Authorization Required</h3>
          <p className="auth-card-desc">
            Your account requires <code>inbound:putaway:execute</code>, <code>inbound:putaway:manage</code>, or <code>inbound:view</code> permissions to operate this module.
          </p>
        </div>
      )}

      {/* TAB 1: TASK QUEUE TABLE */}
      {activeTab === 'queue' && canViewQueue && (
        <div className="queue-view" data-testid="putaway-queue-view">
          <div className="filter-bar card">
            <div className="filter-group flex-2">
              <label htmlFor="putaway-search-input" className="sr-only">
                Search putaway tasks
              </label>
              <div className="ops-search-wrap">
                <span className="ops-search-icon" aria-hidden="true">
                  <AppIcon name="Search" size="sm" color="muted" />
                </span>
                <input
                  id="putaway-search-input"
                  type="text"
                  className="form-input search-input"
                  placeholder="Search SKU, LPN, Bin..."
                  aria-label="Search putaway tasks"
                  value={searchTerm}
                  onChange={(e) => setSearchTerm(e.target.value)}
                  data-testid="search-tasks-input"
                />
                {searchTerm && (
                  <button
                    type="button"
                    className="ops-search-clear"
                    onClick={() => setSearchTerm('')}
                    aria-label="Clear search"
                  >
                    <AppIcon name="X" size="xs" />
                  </button>
                )}
              </div>
            </div>
            <div className="filter-group flex-1">
              <label htmlFor="putaway-status-filter" className="sr-only">
                Filter putaway tasks by status
              </label>
              <select
                id="putaway-status-filter"
                className="form-select status-select"
                aria-label="Filter putaway tasks by status"
                value={taskFilter}
                onChange={(e) => setTaskFilter(e.target.value)}
                data-testid="status-filter-tasks"
              >
                <option value="all">All Statuses</option>
                <option value={PutawayTaskStatus.Pending}>Pending</option>
                <option value={PutawayTaskStatus.Assigned}>Assigned</option>
                <option value={PutawayTaskStatus.Completed}>Completed</option>
                <option value={PutawayTaskStatus.ExceptionHold}>Exception Hold</option>
                <option value={PutawayTaskStatus.ReRouted}>Re-Routed</option>
              </select>
            </div>
          </div>

          <div className="card table-card">
            {loadingTasks ? (
              <div className="table-loading" data-testid="tasks-loading">
                <AppIcon name="RefreshCw" size="md" className="spin-icon" />
                <span>Loading putaway tasks...</span>
              </div>
            ) : (
              <div
                className="table-responsive"
                tabIndex={0}
                role="region"
                aria-label="Putaway tasks table"
              >
                <table className="enterprise-table" data-testid="putaway-tasks-table">
                  <thead>
                    <tr>
                      <th>Priority</th>
                      <th>LPN</th>
                      <th>SKU</th>
                      <th className="num-col">Quantity</th>
                      <th>Source Lane</th>
                      <th>Suggested Bin</th>
                      <th>Status</th>
                      <th>Created At</th>
                    </tr>
                  </thead>
                  <tbody>
                    {tasks.length === 0 ? (
                      <tr>
                        <td colSpan={8} className="empty-row" data-testid="empty-tasks-row">
                          No putaway tasks found. Click &quot;Generate Directed Tasks&quot; to slot received staging items.
                        </td>
                      </tr>
                    ) : (
                      tasks.map((task) => (
                        <tr key={task.id} data-testid={`task-row-${task.id}`}>
                          <td>{getPriorityBadge(task.priority)}</td>
                          <td className="code-font fw-600">{task.lpnCode || '—'}</td>
                          <td className="fw-600">{task.sku}</td>
                          <td className="num-col fw-700">{task.quantity}</td>
                          <td className="code-font">{task.sourceLocationCode}</td>
                          <td className="code-font highlight-bin">{task.suggestedLocationCode}</td>
                          <td>{getStatusBadge(task.status)}</td>
                          <td className="text-muted">
                            {formatTime(task.createdAtUtc, { timeZone: activeFacility?.timezone, countryCode: activeFacility?.countryCode })}
                          </td>
                        </tr>
                      ))
                    )}
                  </tbody>
                </table>
              </div>
            )}
          </div>
        </div>
      )}

      {/* TAB 2: RF DIRECTED WORK CARD */}
      {activeTab === 'rf' && !canExecute && (
        <div className="card authorization-required-card" data-testid="rf-auth-required">
          <AppIcon name="Lock" size="lg" color="muted" />
          <h3 className="auth-card-title">RF Execution Authorization Required</h3>
          <p className="auth-card-desc">
            Your account requires <code>inbound:putaway:execute</code> permission to access the mobile RF execution workstation.
          </p>
        </div>
      )}

      {activeTab === 'rf' && canExecute && (
        <div className="rf-view" data-testid="rf-execution-view">
          {loadingNext ? (
            <div className="card loading-card" data-testid="rf-loading">
              <AppIcon name="RefreshCw" size="lg" className="spin-icon" color="primary" />
              <span>Fetching next directed task...</span>
            </div>
          ) : rfError ? (
            <div className="card rf-error-card" data-testid="rf-error-card">
              <div className="error-icon-wrapper">
                <AppIcon name="AlertTriangle" size="lg" color="danger" />
              </div>
              <h2 className="error-title">Failed to Load Putaway Task</h2>
              <p className="error-desc">{rfError}</p>
              <button
                type="button"
                className="btn btn-primary btn-action-lg"
                onClick={() => loadNextTask()}
                data-testid="rf-retry-btn"
              >
                <AppIcon name="RefreshCw" size="md" />
                <span>Retry Fetching Task</span>
              </button>
            </div>
          ) : !nextTask ? (
            <div className="card empty-rf-card" data-testid="rf-no-tasks">
              <div className="empty-icon-wrapper">
                <AppIcon name="CheckCircle2" size="lg" color="success" />
              </div>
              <h2 className="empty-title">All Putaway Tasks Completed!</h2>
              <p className="empty-desc">There are no pending directed putaway tasks for this facility at this time.</p>
              {canManage && (
                <button
                  type="button"
                  className="btn btn-primary btn-action-lg"
                  onClick={handleGenerateTasks}
                  disabled={isGenerating}
                >
                  <AppIcon name="Sparkles" size="md" />
                  <span>{isGenerating ? 'Generating...' : 'Scan Staging & Generate Tasks'}</span>
                </button>
              )}
            </div>
          ) : (
            <div className="rf-task-container">
              <div className="rf-task-card card" data-testid="rf-task-card">
                {/* HIGH LEGIBILITY TASK HEADER */}
                <div className="rf-task-header">
                  <div className="rf-task-meta">
                    <span className="rf-task-label">NEXT DIRECTED TASK</span>
                    <h2 className="rf-task-sku">{nextTask.sku}</h2>
                    <span className="rf-task-desc">{nextTask.itemDescription || 'Warehouse Item'}</span>
                  </div>
                  <div className="rf-badges">
                    {getPriorityBadge(nextTask.priority)}
                    {getStatusBadge(nextTask.status)}
                  </div>
                </div>

                {/* VISUAL ROUTING DISPLAY: STRONG SEPARATION BETWEEN SOURCE AND DESTINATION */}
                <div className="rf-routing-display">
                  <div className="routing-step source-step">
                    <span className="step-label">
                      <AppIcon name="ArrowDownToLine" size="sm" /> PICK FROM SOURCE
                    </span>
                    <div className="step-val code-font">{nextTask.sourceLocationCode}</div>
                    <span className="step-sub">Transient Staging Lane</span>
                  </div>
                  <div className="routing-arrow" aria-hidden="true">&rarr;</div>
                  <div className="routing-step destination-step">
                    <span className="step-label">
                      <AppIcon name="MapPin" size="sm" /> PUT TO TARGET BIN
                    </span>
                    <div className="step-val code-font">{nextTask.suggestedLocationCode}</div>
                    <span className="step-sub barcode-hint code-font">
                      Barcode: <strong>{nextTask.suggestedLocationBarcode}</strong>
                    </span>
                  </div>
                </div>

                <div className="rf-metrics-row">
                  <div className="metric-cell">
                    <span className="meta-label">Quantity to Relocate:</span>
                    <span className="meta-val fw-700">{nextTask.quantity} units</span>
                  </div>
                  <div className="metric-cell">
                    <span className="meta-label">Pallet / Container LPN:</span>
                    <span className="meta-val code-font fw-700">{nextTask.lpnCode || 'None Assigned'}</span>
                  </div>
                  {nextTask.lotNumber && (
                    <div className="metric-cell">
                      <span className="meta-label">Lot Number:</span>
                      <span className="meta-val code-font">{nextTask.lotNumber}</span>
                    </div>
                  )}
                </div>

                {/* NUMBERED TWO-STEP SCAN GUIDANCE FORM */}
                <form onSubmit={handleConfirmPutaway} className="rf-scan-form" data-testid="dual-scan-form">
                  <div className="scan-section-header">
                    <h3 className="section-title">Dual-Scan Barcode Verification</h3>
                    <p className="section-subtitle">
                      Scan container LPN tag followed by target shelf bin tag. Dual matching guarantees stock accuracy.
                    </p>
                  </div>

                  <div className="scan-inputs-grid">
                    {/* STEP 1: LPN SCANNER INPUT */}
                    <div className="scan-step-box">
                      <div className="step-badge-row">
                        <span className="scan-step-number">Step 1</span>
                        <label htmlFor="scan-lpn-input" className="scan-step-title">
                          Scan Container LPN Barcode *
                        </label>
                      </div>
                      <input
                        ref={scanLpnInputRef}
                        id="scan-lpn-input"
                        type="text"
                        className="form-input scan-input"
                        placeholder="Scan Pallet LPN"
                        value={scannedLpn}
                        onChange={(e) => setScannedLpn(e.target.value)}
                        required
                        autoComplete="off"
                        data-testid="input-scanned-lpn"
                      />
                      <span className="input-hint">
                        Expected: {nextTask.lpnCode || 'Any'}
                      </span>
                    </div>

                    {/* STEP 2: BIN SCANNER INPUT */}
                    <div className="scan-step-box target-step-box">
                      <div className="step-badge-row">
                        <span className="scan-step-number target-step-badge">Step 2</span>
                        <label htmlFor="scan-bin-input" className="scan-step-title">
                          Scan Destination Bin Tag Barcode *
                        </label>
                      </div>
                      <input
                        id="scan-bin-input"
                        type="text"
                        className="form-input scan-input target-bin-input"
                        placeholder="Scan Shelf / Bin Tag"
                        value={scannedLocationBarcode}
                        onChange={(e) => setScannedLocationBarcode(e.target.value)}
                        required
                        autoComplete="off"
                        data-testid="input-scanned-bin"
                      />
                      <span className="input-hint">
                        Expected: {nextTask.suggestedLocationBarcode}
                      </span>
                    </div>
                  </div>

                  <div className="checkbox-row">
                    <label className="checkbox-label">
                      <input
                        type="checkbox"
                        checked={allowOverride}
                        onChange={(e) => setAllowOverride(e.target.checked)}
                        data-testid="override-bin-checkbox"
                      />
                      <span>Authorize Target Bin Override (Requires Supervisor/Floor Lead Clearance)</span>
                    </label>
                  </div>

                  <div className="rf-form-actions">
                    <button
                      type="submit"
                      className="btn btn-success btn-action-lg flex-2"
                      disabled={isConfirming || !scannedLpn.trim() || !scannedLocationBarcode.trim()}
                      data-testid="confirm-putaway-btn"
                    >
                      <AppIcon name="CheckCircle2" size="md" />
                      <span>{isConfirming ? 'Relocating Stock...' : 'Confirm Dual-Scan & Putaway'}</span>
                    </button>
                    <button
                      type="button"
                      className="btn btn-danger btn-action-lg flex-1"
                      onClick={() => setShowExceptionModal(true)}
                      data-testid="report-putaway-exception-btn"
                    >
                      <AppIcon name="AlertTriangle" size="md" />
                      <span>Report Exception</span>
                    </button>
                  </div>
                </form>
              </div>
            </div>
          )}
        </div>
      )}

      {/* REPORT EXCEPTION MODAL */}
      {showExceptionModal && nextTask && (
        <div
          ref={exceptionModalRef}
          className="modal-overlay"
          role="dialog"
          aria-modal="true"
          aria-labelledby="exception-modal-title"
          data-testid="putaway-exception-modal"
        >
          <div className="modal-card">
            <div className="modal-header">
              <div className="modal-title-group">
                <AppIcon name="AlertTriangle" size="md" color="warning" />
                <h2 id="exception-modal-title" className="modal-title">Report Putaway Obstruction</h2>
              </div>
              <button
                type="button"
                className="modal-close-btn"
                onClick={() => setShowExceptionModal(false)}
                aria-label="Close modal dialog"
              >
                <AppIcon name="X" size="sm" />
              </button>
            </div>
            <form onSubmit={handleReportException}>
              <div className="modal-body">
                <div className="form-group">
                  <label htmlFor="exception-reason-select" className="form-label">
                    Exception Reason *
                  </label>
                  <select
                    id="exception-reason-select"
                    className="form-select scan-select-input"
                    value={exceptionReason}
                    onChange={(e) => setExceptionReason(e.target.value)}
                    data-testid="exception-reason-select"
                  >
                    <option value="Obstructed Aisle">Obstructed Aisle / Forklift Congestion</option>
                    <option value="Bin Damaged">Bin Physically Damaged / Structural Defect</option>
                    <option value="Bin Full">Bin Already Full / Capacity Exceeded</option>
                    <option value="Wrong Dimension">Product Dimensions Exceed Shelf Opening</option>
                    <option value="Quarantine Required">Packaging Compromised on Transit</option>
                  </select>
                </div>

                <div className="checkbox-row">
                  <label className="checkbox-label">
                    <input
                      type="checkbox"
                      checked={autoReRoute}
                      onChange={(e) => setAutoReRoute(e.target.checked)}
                    />
                    <span>Trigger Dynamic Slotting Re-route</span>
                  </label>
                </div>
              </div>

              <div className="modal-actions">
                <button
                  type="button"
                  className="btn btn-secondary btn-action-md"
                  onClick={() => setShowExceptionModal(false)}
                >
                  Cancel
                </button>
                <button
                  type="submit"
                  className="btn btn-danger btn-action-md"
                  disabled={isReportingException}
                  data-testid="submit-putaway-exception-btn"
                >
                  {isReportingException ? 'Submitting...' : 'Submit Exception'}
                </button>
              </div>
            </form>
          </div>
        </div>
      )}

    </div>
  );
};
