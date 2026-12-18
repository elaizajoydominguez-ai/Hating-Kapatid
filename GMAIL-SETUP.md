# Gmail SMTP Setup

## Requirements

- A Gmail account
- Two-Step Verification enabled
- A Google App Password

## Setup Instructions

1. Sign in to your Google account.
2. Open Google Account Security.
3. Enable Two-Step Verification.
4. Open the App Passwords section.
5. Generate an App Password.
6. Store the generated password securely.

## SMTP Configuration

Host: smtp.gmail.com

Port: 587

Security: STARTTLS

Username: Your Gmail address

Password: Your Google App Password

## Application Configuration

Use .NET User Secrets to store the SMTP credentials:

dotnet user-secrets init

dotnet user-secrets set "Smtp:Username" "your-email@gmail.com"

dotnet user-secrets set "Smtp:Password" "your-app-password"

Never upload your Gmail App Password to GitHub.
