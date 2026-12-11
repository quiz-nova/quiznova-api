using MediatR;

using Microsoft.Extensions.Logging;

using QuizNova.Application.Common.Caching;
using QuizNova.Application.Common.Errors;
using QuizNova.Application.Common.Interfaces;
using QuizNova.Application.Features.Instructors.DTOs;
using QuizNova.Application.Features.Instructors.Mappers;
using QuizNova.Domain.Common.Results;
using QuizNova.Domain.Entities.Identity;
using QuizNova.Domain.Entities.Users.Admins;
using QuizNova.Domain.Entities.Users.Instructors;
using QuizNova.Domain.Entities.Users.UserPersonalInformation;

namespace QuizNova.Application.Features.Instructors.Commands.CreateInstructor;

public sealed class CreateInstructorCommandHandler(
    IMongoDbContext mongoContext,
    IAuthService authService,
    ILogger<CreateInstructorCommandHandler> logger,
    ICacheInvalidator cacheInvalidator,
    IUser currentUser)
    : IRequestHandler<CreateInstructorCommand, Result<InstructorDto>>
{
    public async Task<Result<InstructorDto>> Handle(CreateInstructorCommand request, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(currentUser.Id) || !Guid.TryParse(currentUser.Id, out var currentUserId))
        {
            return ApplicationErrors.UserIdClaimInvalid;
        }

        var isExecutingUserAdmin = await mongoContext.Users
            .Find(u => u.Id == currentUserId && u is Admin)
            .AnyAsync(ct);

        if (!isExecutingUserAdmin)
        {
            return ApplicationErrors.AdminNotFound(currentUserId);
        }

        logger.LogInformation("Creating instructor with email: {Email}", request.PersonalInformation.Email);

        if (!Enum.TryParse<UserRole>(request.Role, true, out var role))
        {
            logger.LogWarning("Instructor creation failed: Invalid role {Role}", request.Role);
            return ApplicationErrors.UserRoleInvalid(request.Role);
        }

        if (role != UserRole.Instructor)
        {
            logger.LogWarning("Instructor creation failed: Role {Role} is not Instructor", request.Role);
            return ApplicationErrors.CreateInstructorRoleInvalid(request.Role);
        }

        if (await mongoContext.Users.CountDocumentsAsync(
                u => u.PersonalInformation.Email == request.PersonalInformation.Email,
                cancellationToken: ct) > 0)
        {
            logger.LogWarning("Instructor creation failed: Email {Email} already exists", request.PersonalInformation.Email);
            return ApplicationErrors.UserEmailAlreadyExists(request.PersonalInformation.Email);
        }

        if (await mongoContext.Users.CountDocumentsAsync(
                u => u.PersonalInformation.PhoneNumber == request.PersonalInformation.PhoneNumber,
                cancellationToken: ct) > 0)
        {
            logger.LogWarning("Instructor creation failed: Phone number {PhoneNumber} already exists",
                request.PersonalInformation.PhoneNumber);
            return ApplicationErrors.UserPhoneNumberAlreadyExists(request.PersonalInformation.PhoneNumber);
        }

        var identityResult = await authService.RegisterUserAsync(
            request.PersonalInformation.Email,
            request.Password,
            nameof(UserRole.Instructor));

        if (identityResult.IsError)
        {
            logger.LogWarning("Instructor creation failed: Error registering identity user. Error: {ErrorDescription}",
                identityResult.TopError.Description);
            return identityResult.Errors;
        }

        var userId = Guid.Parse(identityResult.Value);

        var personalInformationResult = PersonalInformation.Create(
            request.PersonalInformation.Name,
            request.PersonalInformation.Email,
            request.PersonalInformation.PhoneNumber);

        if (personalInformationResult.IsError)
        {
            logger.LogWarning(
                "Instructor creation failed: Error creating personal information. Error: {ErrorDescription}",
                personalInformationResult.TopError.Description);
            return personalInformationResult.TopError;
        }

        var createInstructorResult = Instructor.Create(
            userId,
            personalInformationResult.Value);

        if (createInstructorResult.IsError)
        {
            logger.LogWarning("Instructor creation failed: Error creating instructor entity. Error: {ErrorDescription}",
                createInstructorResult.TopError.Description);
            return createInstructorResult.TopError;
        }

        await mongoContext.Users.InsertOneAsync(createInstructorResult.Value, cancellationToken: ct);
        await cacheInvalidator.InvalidateAsync([CacheTags.Instructors], ct);

        logger.LogInformation("Successfully created instructor {InstructorId} with email {Email}",
            createInstructorResult.Value.Id,
            request.PersonalInformation.Email);

        return createInstructorResult.Value.ToInstructorDto(0, 0);
    }
}
