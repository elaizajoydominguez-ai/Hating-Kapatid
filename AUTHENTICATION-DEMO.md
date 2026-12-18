# Hating Kapatid Authentication Demo

## Features

- User Registration
- User Login
- Password Hashing
- Cookie Authentication
- User Logout
- Forgot Password
- Password Reset through Gmail

## Account Endpoints

| Method | Endpoint |
|---|---|
| POST | /Account/Register |
| POST | /Account/Login |
| POST | /Account/Logout |
| POST | /Account/ForgotPassword |
| POST | /Account/ResetPassword |

## Registration Example

{
  "fullName": "Juan Dela Cruz",
  "email": "juan@gmail.com",
  "password": "Password123"
}

## Login Example

{
  "email": "juan@gmail.com",
  "password": "Password123"
}

## Forgot Password Example

{
  "email": "juan@gmail.com"
}

## Password Reset Example

{
  "email": "juan@gmail.com",
  "token": "YOUR_RESET_TOKEN",
  "newPassword": "NewPassword123"
}

## Notes

- Passwords are hashed before storage.
- Reset tokens expire after 15 minutes.
- Authentication uses cookies.
- Account data is currently stored in application memory.
