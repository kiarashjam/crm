using ACI.Application.Common;
using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.Domain.Entities;
using ACI.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace ACI.Application.Services;

/// <summary>
/// Service for managing tasks in the CRM system.
/// </summary>
public class TaskService : ITaskService
{
    private readonly ITaskRepository _repository;
    private readonly IWorkspaceRecords _records;
    private readonly ICollaborationNotifier _notifier;
    private readonly IOrganizationRepository _organizations;
    private readonly ILogger<TaskService> _logger;

    public TaskService(ITaskRepository repository, IWorkspaceRecords records, ICollaborationNotifier notifier, IOrganizationRepository organizations, ILogger<TaskService> logger)
    {
        _repository = repository;
        _records = records;
        _notifier = notifier;
        _organizations = organizations;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<PagedResult<TaskDto>> GetPagedAsync(
        Guid userId,
        Guid? organizationId,
        int page,
        int pageSize,
        string? search = null,
        TaskFilterParams? filters = null,
        CancellationToken ct = default)
    {
        _logger.LogDebug("Getting paged tasks for user {UserId} in organization {OrganizationId}, page {Page}, pageSize {PageSize}, search '{Search}'", 
            userId, organizationId, page, pageSize, search);

        var skip = (page - 1) * pageSize;
        var (items, totalCount) = await _repository.GetPagedAsync(
            userId,
            organizationId,
            skip,
            pageSize,
            search,
            filters?.Status,
            filters?.Priority,
            filters?.OverdueOnly,
            WorkScope.IsMine(filters?.Scope),
            ct);

        _logger.LogDebug("Retrieved {Count} of {Total} tasks for user {UserId}", items.Count, totalCount, userId);

        return PagedResult<TaskDto>.Create(
            items.Select(Map).ToList(),
            totalCount,
            page,
            pageSize);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TaskDto>> GetTasksAsync(
        Guid userId, 
        Guid? organizationId, 
        TaskFilterParams filters, 
        CancellationToken ct = default)
    {
        _logger.LogDebug("Getting tasks for user {UserId} with filters", userId);
        
        // Guard against null filters
        filters ??= new TaskFilterParams();
        // "My work": the caller's tasks, as WorkScope reads them, rather than the team's.
        var mine = WorkScope.IsMine(filters.Scope);

        IReadOnlyList<TaskItem> list;
        
        // Filter by lead if specified
        if (!string.IsNullOrEmpty(filters.LeadId) && Guid.TryParse(filters.LeadId, out var leadGuid))
        {
            list = await _repository.GetByLeadIdAsync(leadGuid, userId, organizationId, ct);
        }
        // Filter by deal if specified
        else if (!string.IsNullOrEmpty(filters.DealId) && Guid.TryParse(filters.DealId, out var dealGuid))
        {
            list = await _repository.GetByDealIdAsync(dealGuid, userId, organizationId, ct);
        }
        // Filter by contact if specified
        else if (!string.IsNullOrEmpty(filters.ContactId) && Guid.TryParse(filters.ContactId, out var contactGuid))
        {
            list = await _repository.GetByContactIdAsync(contactGuid, userId, organizationId, ct);
        }
        // Filter by assignee if specified
        else if (!string.IsNullOrEmpty(filters.AssigneeId) && Guid.TryParse(filters.AssigneeId, out var assigneeGuid))
        {
            list = await _repository.GetByAssigneeIdAsync(assigneeGuid, userId, organizationId, ct);
        }
        // Only the caller's work: read as such, then narrowed like the team's below.
        else if (mine)
        {
            list = await _repository.GetMineAsync(userId, organizationId, ct);
            if (!string.IsNullOrEmpty(filters.Status) && TryParseStatus(filters.Status, out var myStatus))
                list = list.Where(t => t.Status == myStatus).ToList();
            else if (filters.OverdueOnly == true)
                list = list.Where(t => t.Status != Domain.Enums.TaskStatus.Completed && t.Status != Domain.Enums.TaskStatus.Cancelled
                    && t.DueDateUtc != null && t.DueDateUtc < DateTime.UtcNow).ToList();
        }
        // Filter by status if specified
        else if (!string.IsNullOrEmpty(filters.Status) && TryParseStatus(filters.Status, out var taskStatus))
        {
            list = await _repository.GetByStatusAsync(userId, organizationId, taskStatus, ct);
        }
        // Filter overdue or get all
        else
        {
            list = filters.OverdueOnly == true
                ? await _repository.GetByUserIdAsync(userId, organizationId, true, ct)
                : await _repository.GetByUserIdAsync(userId, organizationId, ct);
        }
        // A record's tasks asked for as "mine" are only the caller's among them.
        if (mine)
        {
            var isMine = WorkScope.TaskOf(userId).Compile();
            list = list.Where(isMine).ToList();
        }
        
        // Apply priority filter if specified
        if (!string.IsNullOrEmpty(filters.Priority) && TryParsePriority(filters.Priority, out var priority))
        {
            list = list.Where(t => t.Priority == priority).ToList();
        }
        
        _logger.LogDebug("Retrieved {Count} tasks for user {UserId}", list.Count, userId);
        return list.Select(Map).ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TaskDto>> GetTasksByLeadIdAsync(
        Guid leadId, 
        Guid userId, 
        Guid? organizationId, 
        CancellationToken ct = default)
    {
        _logger.LogDebug("Getting tasks for lead {LeadId}", leadId);
        var list = await _repository.GetByLeadIdAsync(leadId, userId, organizationId, ct);
        return list.Select(Map).ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TaskDto>> GetTasksByDealIdAsync(
        Guid dealId, 
        Guid userId, 
        Guid? organizationId, 
        CancellationToken ct = default)
    {
        _logger.LogDebug("Getting tasks for deal {DealId}", dealId);
        var list = await _repository.GetByDealIdAsync(dealId, userId, organizationId, ct);
        return list.Select(Map).ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TaskDto>> GetTasksByContactIdAsync(
        Guid contactId, 
        Guid userId, 
        Guid? organizationId, 
        CancellationToken ct = default)
    {
        _logger.LogDebug("Getting tasks for contact {ContactId}", contactId);
        var list = await _repository.GetByContactIdAsync(contactId, userId, organizationId, ct);
        return list.Select(Map).ToList();
    }

    /// <inheritdoc />
    public async Task<Result<TaskDto>> GetByIdAsync(
        Guid id, 
        Guid userId, 
        Guid? organizationId, 
        CancellationToken ct = default)
    {
        _logger.LogDebug("Getting task {TaskId} for user {UserId}", id, userId);
        
        var entity = await _repository.GetByIdWithRelationsAsync(id, userId, organizationId, ct);
        
        if (entity == null)
        {
            _logger.LogWarning("Task {TaskId} not found for user {UserId}", id, userId);
            return DomainErrors.Task.NotFound;
        }
        
        return Map(entity);
    }

    /// <inheritdoc />
    public async Task<Result<TaskDto>> CreateAsync(
        Guid userId, 
        Guid? organizationId, 
        CreateTaskRequest request, 
        CancellationToken ct = default)
    {
        _logger.LogInformation("Creating task for user {UserId} with title '{Title}'", userId, request.Title);
        
        var drafted = await DraftAsync(userId, organizationId, request, ct);
        if (drafted.IsFailure) return drafted.Error;

        try
        {
            var entity = await _repository.AddAsync(drafted.Value, ct);
            // A task made for someone else tells them, whoever or whatever made it, unless
            // a rule made it for an imported row (see CreateTaskRequest.FromImport).
            if (!request.FromImport)
                await _notifier.TaskAssignedAsync(entity, userId, request.MadeBy, ct);

            _logger.LogInformation("Successfully created task {TaskId} with title '{Title}'", entity.Id, entity.Title);
            return Map(entity);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating task for user {UserId}", userId);
            return DomainErrors.General.ServerError;
        }
    }

    /// <inheritdoc />
    public async Task<Result<Foreseen>> ForeseeCreateAsync(Guid userId, Guid? organizationId, CreateTaskRequest request, CancellationToken ct = default) =>
        (await DraftAsync(userId, organizationId, request, ct)).Map(task => new Foreseen(task, null, null) { Tells = task.AssigneeId });

    /// <summary>The task as it is to be saved, or why it may not be.</summary>
    private async Task<Result<TaskItem>> DraftAsync(Guid userId, Guid? organizationId, CreateTaskRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Title))
        {
            _logger.LogWarning("Task creation failed - title is required");
            return DomainErrors.Task.TitleRequired;
        }

        var links = await CheckLinksAsync(null, request.LeadId, request.DealId, request.ContactId, request.AssigneeId, userId, organizationId, ct);
        if (links.IsFailure) return links.Error;

        var status = TryParseStatus(request.Status, out var s) ? s : Domain.Enums.TaskStatus.Todo;
        return new TaskItem
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            OrganizationId = organizationId,
            Title = request.Title,
            Description = request.Description,
            DueDateUtc = request.DueDateUtc,
            ReminderDateUtc = request.ReminderDateUtc,
            Status = status,
            Priority = TryParsePriority(request.Priority, out var p) ? p : TaskPriority.None,
            Completed = status == Domain.Enums.TaskStatus.Completed,
            LeadId = request.LeadId,
            DealId = request.DealId,
            ContactId = request.ContactId,
            AssigneeId = request.AssigneeId,
            Notes = request.Notes,
            Recurrence = NormalizeRecurrence(request.Recurrence),
            CreatedAtUtc = DateTime.UtcNow,
        };
    }

    /// <inheritdoc />
    public async Task<Result<TaskDto>> UpdateAsync(
        Guid id, 
        Guid userId, 
        Guid? organizationId, 
        UpdateTaskRequest request, 
        CancellationToken ct = default)
    {
        _logger.LogInformation("Updating task {TaskId} for user {UserId}", id, userId);
        
        var existing = await _repository.GetByIdWithRelationsAsync(id, userId, organizationId, ct);
        
        if (existing == null)
        {
            _logger.LogWarning("Task {TaskId} not found for update", id);
            return DomainErrors.Task.NotFound;
        }

        // Checked before anything changes: completing a repeating task below saves.
        var links = await CheckLinksAsync(existing, request, userId, organizationId, ct);
        if (links.IsFailure) return links.Error;
        var assigneeBefore = existing.AssigneeId;

        try
        {
            var finished = Edit(existing, request);
            if (finished.IsFailure) return finished.Error;
            if (finished.Value) await OpenNextOccurrenceAsync(existing, ct);
            EditTheRest(existing, request);

            existing.UpdatedAtUtc = DateTime.UtcNow;
            existing.UpdatedByUserId = userId;
            
            existing = await _repository.UpdateAsync(existing, userId, organizationId, ct);
            
            if (existing == null)
            {
                _logger.LogWarning("Task {TaskId} update returned null", id);
                return DomainErrors.Task.NotFound;
            }
            if (existing.AssigneeId != assigneeBefore)
                await _notifier.TaskAssignedAsync(existing, userId, null, ct);

            _logger.LogInformation("Successfully updated task {TaskId}", id);
            return Map(existing);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating task {TaskId}", id);
            return DomainErrors.General.ServerError;
        }
    }

    /// <inheritdoc />
    public async Task<Result<Foreseen>> ForeseeUpdateAsync(Guid id, Guid userId, Guid? organizationId, UpdateTaskRequest request, CancellationToken ct = default)
    {
        var task = await _repository.GetByIdAsync(id, userId, organizationId, ct);
        if (task == null) return DomainErrors.Task.NotFound;
        var links = await CheckLinksAsync(task, request, userId, organizationId, ct);
        if (links.IsFailure) return links.Error;

        var (due, reminder, assignee) = (task.DueDateUtc, task.ReminderDateUtc, task.AssigneeId);
        var edited = Edit(task, request);
        if (edited.IsFailure) return edited.Error;
        EditTheRest(task, request);
        return new Foreseen(task, null, null)
        {
            Tells = task.AssigneeId == assignee ? null : task.AssigneeId,
            Also = !TaskReminderPolicy.IsClosed(task) && task.DueDateUtc != due && task.ReminderDateUtc == reminder && reminder > DateTime.UtcNow
                ? [new("reminder_stays", At: reminder)]
                : [],
        };
    }

    /// <summary>
    /// What an edit says of the task itself, and whether it finishes it: the next one of a series opens then,
    /// before <see cref="EditTheRest"/>, which it does not take over.
    /// </summary>
    private static Result<bool> Edit(TaskItem task, UpdateTaskRequest request)
    {
        if (request.Title != null)
        {
            if (string.IsNullOrWhiteSpace(request.Title))
                return DomainErrors.General.ValidationError;
            task.Title = request.Title.Trim();
        }
        if (request.Description != null) task.Description = request.Description;

        if (request.ClearDueDate == true) task.DueDateUtc = null;
        else if (request.DueDateUtc != null) task.DueDateUtc = request.DueDateUtc;

        var previousReminder = task.ReminderDateUtc;
        if (request.ClearReminderDate == true) task.ReminderDateUtc = null;
        else if (request.ReminderDateUtc != null) task.ReminderDateUtc = request.ReminderDateUtc;
        // A reminder set or moved is a new one to send. ReminderSentAtUtc still said
        // the old one had gone, so a reminder moved to tomorrow never came.
        if (task.ReminderDateUtc != previousReminder) task.ReminderSentAtUtc = null;

        if (request.Status == null || !TryParseStatus(request.Status, out var status)) return false;
        var wasCompleted = task.Status == Domain.Enums.TaskStatus.Completed;
        task.Status = status;
        task.Completed = status == Domain.Enums.TaskStatus.Completed;
        if (task.Completed && !wasCompleted) task.CompletedAtUtc = DateTime.UtcNow;
        else if (!task.Completed && wasCompleted) task.CompletedAtUtc = null;
        return task.Completed && !wasCompleted;
    }

    private static void EditTheRest(TaskItem task, UpdateTaskRequest request)
    {
        // Legacy completed field support
        if (request.Completed != null)
        {
            task.Completed = request.Completed.Value;
            if (request.Completed.Value)
            {
                task.Status = Domain.Enums.TaskStatus.Completed;
                task.CompletedAtUtc ??= DateTime.UtcNow;
            }
            else
            {
                task.Status = Domain.Enums.TaskStatus.Todo;
                task.CompletedAtUtc = null;
            }
        }
        if (request.Priority != null && TryParsePriority(request.Priority, out var priority)) task.Priority = priority;

        if (request.ClearLead == true) task.LeadId = null;
        else if (request.LeadId != null) task.LeadId = request.LeadId;
        if (request.ClearDeal == true) task.DealId = null;
        else if (request.DealId != null) task.DealId = request.DealId;
        if (request.ClearContact == true) task.ContactId = null;
        else if (request.ContactId != null) task.ContactId = request.ContactId;
        if (request.ClearAssignee == true) task.AssigneeId = null;
        else if (request.AssigneeId != null) task.AssigneeId = request.AssigneeId;

        if (request.Notes != null) task.Notes = request.Notes;
        if (request.Recurrence != null) task.Recurrence = NormalizeRecurrence(request.Recurrence);
    }

    /// <inheritdoc />
    public async Task<Result<TaskDto>> UpdateStatusAsync(
        Guid id, 
        Guid userId, 
        Guid? organizationId, 
        string status, 
        CancellationToken ct = default)
    {
        _logger.LogInformation("Updating status of task {TaskId} to '{Status}'", id, status);
        
        if (!TryParseStatus(status, out var taskStatus))
        {
            _logger.LogWarning("Invalid task status: {Status}", status);
            return DomainErrors.Task.InvalidStatus;
        }
            
        var existing = await _repository.GetByIdWithRelationsAsync(id, userId, organizationId, ct);
        
        if (existing == null)
        {
            _logger.LogWarning("Task {TaskId} not found for status update", id);
            return DomainErrors.Task.NotFound;
        }
        
        try
        {
            var wasCompleted = existing.Status == Domain.Enums.TaskStatus.Completed;
            existing.Status = taskStatus;
            existing.Completed = taskStatus == Domain.Enums.TaskStatus.Completed;
            
            // Set completed timestamp
            if (taskStatus == Domain.Enums.TaskStatus.Completed && !wasCompleted)
            {
                existing.CompletedAtUtc = DateTime.UtcNow;
                await OpenNextOccurrenceAsync(existing, ct);
            }
            else if (taskStatus != Domain.Enums.TaskStatus.Completed && wasCompleted)
                existing.CompletedAtUtc = null;
            
            existing.UpdatedAtUtc = DateTime.UtcNow;
            existing.UpdatedByUserId = userId;
            
            existing = await _repository.UpdateAsync(existing, userId, organizationId, ct);
            
            if (existing == null)
            {
                _logger.LogWarning("Task {TaskId} status update returned null", id);
                return DomainErrors.Task.NotFound;
            }
            
            _logger.LogInformation("Successfully updated task {TaskId} status to '{Status}'", id, status);
            return Map(existing);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating task {TaskId} status", id);
            return DomainErrors.General.ServerError;
        }
    }

    /// <inheritdoc />
    public async Task<Result<TaskDto>> AssignTaskAsync(
        Guid id,
        Guid userId,
        Guid? organizationId,
        Guid? assigneeId,
        CancellationToken ct = default)
    {
        var (result, handedOver) = await AssignAsync(id, userId, organizationId, assigneeId, ct);
        if (handedOver != null) await _notifier.TaskAssignedAsync(handedOver, userId, null, ct);
        return result;
    }

    /// <summary>
    /// Gives the task to <paramref name="assigneeId"/>. Also returns the task when that
    /// is a change of hands, for the caller to tell the new assignee: one at a time, or
    /// all at once after a bulk change.
    /// </summary>
    private async Task<(Result<TaskDto> Result, TaskItem? HandedOver)> AssignAsync(
        Guid id, Guid userId, Guid? organizationId, Guid? assigneeId, CancellationToken ct)
    {
        _logger.LogInformation("Assigning task {TaskId} to user {AssigneeId}", id, assigneeId);

        var existing = await _repository.GetByIdWithRelationsAsync(id, userId, organizationId, ct);

        if (existing == null)
        {
            _logger.LogWarning("Task {TaskId} not found for assignment", id);
            return (DomainErrors.Task.NotFound, null);
        }

        var links = await CheckLinksAsync(existing, existing.LeadId, existing.DealId, existing.ContactId, assigneeId, userId, organizationId, ct);
        if (links.IsFailure) return (links.Error, null);
        var assigneeBefore = existing.AssigneeId;

        try
        {
            existing.AssigneeId = assigneeId;
            existing.UpdatedAtUtc = DateTime.UtcNow;
            existing.UpdatedByUserId = userId;

            existing = await _repository.UpdateAsync(existing, userId, organizationId, ct);

            if (existing == null)
            {
                _logger.LogWarning("Task {TaskId} assignment returned null", id);
                return (DomainErrors.Task.NotFound, null);
            }

            _logger.LogInformation("Successfully assigned task {TaskId} to user {AssigneeId}", id, assigneeId);
            return (Map(existing), assigneeId != null && assigneeId != assigneeBefore ? existing : null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error assigning task {TaskId}", id);
            return (DomainErrors.General.ServerError, null);
        }
    }

    /// <inheritdoc />
    public async Task<Result<TaskDto>> LinkToLeadAsync(
        Guid id, 
        Guid userId, 
        Guid? organizationId, 
        Guid? leadId, 
        CancellationToken ct = default)
    {
        _logger.LogInformation("Linking task {TaskId} to lead {LeadId}", id, leadId);
        
        var existing = await _repository.GetByIdWithRelationsAsync(id, userId, organizationId, ct);
        
        if (existing == null)
        {
            _logger.LogWarning("Task {TaskId} not found for lead linking", id);
            return DomainErrors.Task.NotFound;
        }

        var links = await CheckLinksAsync(existing, leadId, existing.DealId, existing.ContactId, existing.AssigneeId, userId, organizationId, ct);
        if (links.IsFailure) return links.Error;
        
        try
        {
            existing.LeadId = leadId;
            existing.UpdatedAtUtc = DateTime.UtcNow;
            existing.UpdatedByUserId = userId;
            
            existing = await _repository.UpdateAsync(existing, userId, organizationId, ct);
            
            if (existing == null)
            {
                _logger.LogWarning("Task {TaskId} lead linking returned null", id);
                return DomainErrors.Task.NotFound;
            }
            
            _logger.LogInformation("Successfully linked task {TaskId} to lead {LeadId}", id, leadId);
            return Map(existing);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error linking task {TaskId} to lead", id);
            return DomainErrors.General.ServerError;
        }
    }

    /// <inheritdoc />
    public async Task<Result<TaskDto>> LinkToDealAsync(
        Guid id, 
        Guid userId, 
        Guid? organizationId, 
        Guid? dealId, 
        CancellationToken ct = default)
    {
        _logger.LogInformation("Linking task {TaskId} to deal {DealId}", id, dealId);
        
        var existing = await _repository.GetByIdWithRelationsAsync(id, userId, organizationId, ct);
        
        if (existing == null)
        {
            _logger.LogWarning("Task {TaskId} not found for deal linking", id);
            return DomainErrors.Task.NotFound;
        }

        var links = await CheckLinksAsync(existing, existing.LeadId, dealId, existing.ContactId, existing.AssigneeId, userId, organizationId, ct);
        if (links.IsFailure) return links.Error;
        
        try
        {
            existing.DealId = dealId;
            existing.UpdatedAtUtc = DateTime.UtcNow;
            existing.UpdatedByUserId = userId;
            
            existing = await _repository.UpdateAsync(existing, userId, organizationId, ct);
            
            if (existing == null)
            {
                _logger.LogWarning("Task {TaskId} deal linking returned null", id);
                return DomainErrors.Task.NotFound;
            }
            
            _logger.LogInformation("Successfully linked task {TaskId} to deal {DealId}", id, dealId);
            return Map(existing);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error linking task {TaskId} to deal", id);
            return DomainErrors.General.ServerError;
        }
    }

    /// <inheritdoc />
    public async Task<Result> DeleteAsync(
        Guid id, 
        Guid userId, 
        Guid? organizationId, 
        CancellationToken ct = default)
    {
        _logger.LogInformation("Deleting task {TaskId} for user {UserId}", id, userId);
        
        try
        {
            var deleted = await _repository.DeleteAsync(id, userId, organizationId, ct);
            
            if (!deleted)
            {
                _logger.LogWarning("Task {TaskId} not found for deletion", id);
                return DomainErrors.Task.NotFound;
            }
            
            _logger.LogInformation("Successfully deleted task {TaskId}", id);
            return Result.Success();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting task {TaskId}", id);
            return DomainErrors.General.ServerError;
        }
    }

    /// <inheritdoc />
    public async Task<(IReadOnlyList<TaskDto> Items, bool More)> GetOpenWorkAsync(
        Guid userId, Guid? organizationId, bool mineOnly, int take, CancellationToken ct = default)
    {
        // One more than asked for says whether the list was cut short.
        var tasks = await _repository.GetOpenAsync(userId, organizationId, mineOnly, take + 1, ct);
        return (tasks.Take(take).Select(Map).ToList(), tasks.Count > take);
    }

    /// <inheritdoc />
    public async Task<TaskStatsDto> GetStatsAsync(
        Guid userId,
        Guid? organizationId,
        string? scope = null,
        CancellationToken ct = default)
    {
        _logger.LogDebug("Getting task stats for user {UserId}", userId);

        // The figures above the list count what the list shows: my tasks, or the team's.
        var tasks = WorkScope.IsMine(scope)
            ? await _repository.GetMineAsync(userId, organizationId, ct)
            : await _repository.GetByUserIdAsync(userId, organizationId, ct);
        var now = DateTime.UtcNow;
        var today = now.Date;
        
        return new TaskStatsDto(
            Total: tasks.Count,
            Todo: tasks.Count(t => t.Status == Domain.Enums.TaskStatus.Todo),
            InProgress: tasks.Count(t => t.Status == Domain.Enums.TaskStatus.InProgress),
            Completed: tasks.Count(t => t.Status == Domain.Enums.TaskStatus.Completed),
            Cancelled: tasks.Count(t => t.Status == Domain.Enums.TaskStatus.Cancelled),
            Overdue: tasks.Count(t => t.Status != Domain.Enums.TaskStatus.Completed && 
                                      t.Status != Domain.Enums.TaskStatus.Cancelled &&
                                      t.DueDateUtc != null && t.DueDateUtc < now),
            DueToday: tasks.Count(t => t.Status != Domain.Enums.TaskStatus.Completed && 
                                       t.Status != Domain.Enums.TaskStatus.Cancelled &&
                                       t.DueDateUtc != null && 
                                       t.DueDateUtc.Value.Date == today),
            HighPriority: tasks.Count(t => t.Status != Domain.Enums.TaskStatus.Completed && 
                                          t.Status != Domain.Enums.TaskStatus.Cancelled &&
                                          t.Priority == TaskPriority.High)
        );
    }

    private static TaskDto Map(TaskItem e) =>
        new TaskDto(
            Id: e.Id,
            Title: e.Title,
            Description: e.Description,
            DueDateUtc: e.DueDateUtc,
            ReminderDateUtc: e.ReminderDateUtc,
            Status: StatusToString(e.Status),
            Priority: PriorityToString(e.Priority),
            Completed: e.Completed,
            LeadId: e.LeadId,
            DealId: e.DealId,
            ContactId: e.ContactId,
            AssigneeId: e.AssigneeId,
            AssigneeName: e.Assignee?.Name,
            LeadName: e.Lead?.Name,
            DealName: e.Deal?.Name,
            ContactName: e.Contact?.Name,
            Notes: e.Notes,
            CreatedAtUtc: e.CreatedAtUtc,
            UpdatedAtUtc: e.UpdatedAtUtc,
            CompletedAtUtc: e.CompletedAtUtc,
            Recurrence: e.Recurrence
        );

    private static string StatusToString(Domain.Enums.TaskStatus status) => status switch
    {
        Domain.Enums.TaskStatus.Todo => "todo",
        Domain.Enums.TaskStatus.InProgress => "in_progress",
        Domain.Enums.TaskStatus.Completed => "completed",
        Domain.Enums.TaskStatus.Cancelled => "cancelled",
        _ => "todo"
    };

    private static bool TryParseStatus(string? status, out Domain.Enums.TaskStatus result)
    {
        result = status?.ToLowerInvariant() switch
        {
            "todo" => Domain.Enums.TaskStatus.Todo,
            "in_progress" or "inprogress" => Domain.Enums.TaskStatus.InProgress,
            "completed" or "done" => Domain.Enums.TaskStatus.Completed,
            "cancelled" or "canceled" => Domain.Enums.TaskStatus.Cancelled,
            _ => Domain.Enums.TaskStatus.Todo
        };
        return !string.IsNullOrEmpty(status);
    }

    private static string PriorityToString(TaskPriority priority) => priority switch
    {
        TaskPriority.High => "high",
        TaskPriority.Medium => "medium",
        TaskPriority.Low => "low",
        _ => "none"
    };

    private static bool TryParsePriority(string? priority, out TaskPriority result)
    {
        result = priority?.ToLowerInvariant() switch
        {
            "high" => TaskPriority.High,
            "medium" => TaskPriority.Medium,
            "low" => TaskPriority.Low,
            "none" => TaskPriority.None,
            _ => TaskPriority.None
        };
        return !string.IsNullOrEmpty(priority);
    }

    /// <inheritdoc />
    public async Task<Result<BulkTaskResult>> BulkUpdateAsync(
        Guid userId,
        Guid? organizationId,
        BulkTaskRequest request,
        CancellationToken ct = default)
    {
        _logger.LogInformation("Bulk {Action} for {Count} tasks by user {UserId}", 
            request.Action, request.TaskIds.Length, userId);

        if (request.TaskIds.Length == 0)
            return new BulkTaskResult(0, 0, 0);

        var validActions = new[] { "status", "priority", "assignee", "delete" };
        var action = request.Action.ToLowerInvariant();
        if (!validActions.Contains(action))
            return DomainErrors.General.ValidationError;

        // Upfront validation: ensure required parameters are present for specific actions
        if (action == "status" && string.IsNullOrWhiteSpace(request.Status))
            return DomainErrors.General.ValidationError;
        if (action == "priority" && string.IsNullOrWhiteSpace(request.Priority))
            return DomainErrors.General.ValidationError;
        // Refused once for the whole batch, as a bulk lead owner change is, rather than
        // reported back as every task having failed.
        if (action == "assignee" && request.AssigneeId is Guid bulkAssignee)
        {
            if (!await _records.IsAssignableAsync(bulkAssignee, userId, organizationId, ct))
                return DomainErrors.Link.AssigneeNotMember;
            // None is given either when one of them is on a private deal the new assignee cannot see.
            foreach (var taskId in request.TaskIds)
            {
                var task = await _repository.GetByIdWithRelationsAsync(taskId, userId, organizationId, ct);
                if (task?.DealId == null) continue;
                var links = await CheckLinksAsync(task, task.LeadId, task.DealId, task.ContactId, bulkAssignee, userId, organizationId, ct);
                if (links.IsFailure) return links.Error;
            }
        }

        int succeeded = 0;
        int failed = 0;
        var handedOver = new List<TaskItem>();

        foreach (var taskId in request.TaskIds)
        {
            try
            {
                Result result;
                if (action == "assignee")
                {
                    var (assigned, task) = await AssignAsync(taskId, userId, organizationId, request.AssigneeId, ct);
                    if (task != null) handedOver.Add(task);
                    result = assigned;
                }
                else
                {
                    result = action switch
                    {
                        "status" when request.Status != null =>
                            await UpdateStatusAsync(taskId, userId, organizationId, request.Status, ct),
                        "priority" when request.Priority != null =>
                            await UpdatePriorityAsync(taskId, userId, organizationId, request.Priority, ct),
                        "delete" =>
                            await DeleteAsync(taskId, userId, organizationId, ct),
                        _ => DomainErrors.General.ValidationError
                    };
                }

                if (result.IsSuccess) succeeded++;
                else failed++;
            }
            catch
            {
                failed++;
            }
        }

        // One notification for the lot, not one per task handed over.
        if (request.AssigneeId is Guid newAssignee && handedOver.Count > 0)
            await _notifier.TasksAssignedAsync(newAssignee, handedOver, userId, ct);

        _logger.LogInformation("Bulk {Action} completed: {Succeeded}/{Total} succeeded", 
            request.Action, succeeded, request.TaskIds.Length);

        return new BulkTaskResult(request.TaskIds.Length, succeeded, failed);
    }

    private async Task<Result<TaskDto>> UpdatePriorityAsync(
        Guid id, Guid userId, Guid? organizationId, string priority, CancellationToken ct)
    {
        var existing = await _repository.GetByIdWithRelationsAsync(id, userId, organizationId, ct);
        if (existing == null) return DomainErrors.Task.NotFound;

        if (TryParsePriority(priority, out var parsed))
        {
            existing.Priority = parsed;
            existing.UpdatedAtUtc = DateTime.UtcNow;
            existing.UpdatedByUserId = userId;
            var updated = await _repository.UpdateAsync(existing, userId, organizationId, ct);
            return updated != null ? Map(updated) : DomainErrors.General.ServerError;
        }

        return DomainErrors.General.ValidationError;
    }

    /// <summary>
    /// The links a write leaves on a task, checked against the workspace. Only what the
    /// write changes is checked, so a task whose assignee has since left can still be
    /// edited, or moved to another deal. A new deal or a new assignee brings the other
    /// into the check, because whoever the task is for has to be able to open its deal.
    /// </summary>
    private Task<Result> CheckLinksAsync(
        TaskItem? current, Guid? leadId, Guid? dealId, Guid? contactId, Guid? assigneeId,
        Guid userId, Guid? organizationId, CancellationToken ct)
    {
        var dealChanges = dealId != current?.DealId;
        var assigneeChanges = assigneeId != current?.AssigneeId;
        return _records.CheckLinksAsync(userId, organizationId, new RecordLinks
        {
            LeadId = leadId != current?.LeadId ? leadId : null,
            ContactId = contactId != current?.ContactId ? contactId : null,
            DealId = dealChanges || (assigneeChanges && assigneeId != null) ? dealId : null,
            AssigneeId = assigneeChanges ? assigneeId : null,
            KeptAssigneeId = assigneeChanges ? null : assigneeId,
        }, ct);
    }

    private Task<Result> CheckLinksAsync(TaskItem existing, UpdateTaskRequest request, Guid userId, Guid? organizationId, CancellationToken ct) => CheckLinksAsync(
        existing,
        request.ClearLead == true ? null : request.LeadId ?? existing.LeadId,
        request.ClearDeal == true ? null : request.DealId ?? existing.DealId,
        request.ClearContact == true ? null : request.ContactId ?? existing.ContactId,
        request.ClearAssignee == true ? null : request.AssigneeId ?? existing.AssigneeId,
        userId, organizationId, ct);

    private static string? NormalizeRecurrence(string? value)
    {
        var text = (value ?? "").Trim().ToLowerInvariant();
        return text is "daily" or "weekly" or "monthly" ? text : null;
    }

    private async Task OpenNextOccurrenceAsync(TaskItem completed, CancellationToken ct)
    {
        var recurrence = NormalizeRecurrence(completed.Recurrence);
        if (recurrence == null || completed.DueDateUtc == null) return;
        // The series carries on in the next task. Left on this one, reopening it and
        // completing it again opened a second copy of the next.
        completed.Recurrence = null;
        var zone = RegionalSettings.ZoneOf(completed.OrganizationId is Guid org ? (await _organizations.GetByIdAsync(org, ct))?.TimeZone : null);
        var nextDue = NextDue(completed.DueDateUtc.Value, recurrence, zone);
        await _repository.AddAsync(new TaskItem
        {
            Id = Guid.NewGuid(),
            UserId = completed.UserId,
            OrganizationId = completed.OrganizationId,
            Title = completed.Title,
            Description = completed.Description,
            DueDateUtc = nextDue,
            // As far ahead of the due date as this one was. Not carried over, a weekly
            // task reminded the first week only.
            ReminderDateUtc = completed.ReminderDateUtc is DateTime reminder
                ? nextDue - (completed.DueDateUtc.Value - reminder)
                : null,
            Status = Domain.Enums.TaskStatus.Todo,
            Priority = completed.Priority,
            AssigneeId = completed.AssigneeId,
            LeadId = completed.LeadId,
            DealId = completed.DealId,
            ContactId = completed.ContactId,
            IsPrivate = completed.IsPrivate,
            Notes = completed.Notes,
            Recurrence = recurrence,
            CreatedAtUtc = DateTime.UtcNow,
        }, ct);
    }

    /// <summary>
    /// The same time of day on the clock of the workspace, a day, a week or a month later: counted in UTC, a Friday's task
    /// moved to the Saturday when summer time began. A day without a time is kept as its UTC midnight and goes on as that.
    /// </summary>
    internal static DateTime NextDue(DateTime dueUtc, string recurrence, TimeZoneInfo zone)
    {
        DateTime Later(DateTime from) => recurrence switch { "daily" => from.AddDays(1), "weekly" => from.AddDays(7), _ => from.AddMonths(1) };
        if (dueUtc.TimeOfDay == TimeSpan.Zero) return Later(dueUtc);
        var next = Later(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(dueUtc, DateTimeKind.Utc), zone));
        // The hour that the clocks jump over in spring.
        while (zone.IsInvalidTime(next)) next = next.AddMinutes(30);
        return TimeZoneInfo.ConvertTimeToUtc(next, zone);
    }
}
