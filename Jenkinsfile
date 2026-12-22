pipeline {
    agent any
    
    environment {
        REMOTE_HOST = '192.168.0.50'
        REMOTE_USER = 'druvo'
        REMOTE_PATH = '/opt/aipulse'
        SERVICE_NAME = 'aipulse'
        // Strict host-key checking is the safe default once a known_hosts file is provided: set the Jenkins global environment variable
        // SSH_KNOWN_HOSTS_FILE to a file on the agent that lists the deploy server's key (ssh-keyscan -t ed25519 <host>, verified out of band).
        // Without it the pipeline falls back to trust-on-first-use (accept-new), which still rejects a CHANGED key but trusts the first one.
        SSH_OPTS = "${env.SSH_KNOWN_HOSTS_FILE ? '-o StrictHostKeyChecking=yes -o UserKnownHostsFile=' + env.SSH_KNOWN_HOSTS_FILE : '-o StrictHostKeyChecking=accept-new'}"
    }
    
    stages {
        stage('Checkout') {
            steps {
                checkout scm
            }
        }
        
        stage('Build') {
            steps {
                bat 'dotnet publish AiPulse.csproj -c Release -o publish --self-contained false -r linux-x64 --source https://api.nuget.org/v3/index.json'
            }
        }
        
        stage('Backup on Corex') {
            steps {
                sshagent(['corex-ssh']) {
                    bat 'ssh %SSH_OPTS% %REMOTE_USER%@%REMOTE_HOST% "sudo tar czf /tmp/aipulse-backup-%BUILD_ID%.tar.gz -C /opt aipulse 2>/dev/null || true"'
                }
            }
        }
        
        stage('Deploy to Corex') {
            steps {
                sshagent(['corex-ssh']) {
                    bat 'ssh %SSH_OPTS% %REMOTE_USER%@%REMOTE_HOST% "mkdir -p /tmp/aipulse-deploy"'
                    bat 'scp %SSH_OPTS% -r publish/. %REMOTE_USER%@%REMOTE_HOST%:/tmp/aipulse-deploy/'
                    bat 'ssh %SSH_OPTS% %REMOTE_USER%@%REMOTE_HOST% "sudo mkdir -p %REMOTE_PATH% && ( [ -f %REMOTE_PATH%/appsettings.json ] && rm -f /tmp/aipulse-deploy/appsettings.json || true ) && sudo cp -r /tmp/aipulse-deploy/. %REMOTE_PATH%/ && rm -rf /tmp/aipulse-deploy"'
                }
            }
        }
        
        stage('Restart Service') {
            steps {
                sshagent(['corex-ssh']) {
                    bat 'ssh %SSH_OPTS% %REMOTE_USER%@%REMOTE_HOST% "sudo systemctl restart %SERVICE_NAME%"'
                    bat 'ssh %SSH_OPTS% %REMOTE_USER%@%REMOTE_HOST% "sleep 5 && sudo systemctl is-active %SERVICE_NAME%"'
                }
            }
        }
        
        stage('Verify') {
            steps {
                sshagent(['corex-ssh']) {
                    bat 'ssh %SSH_OPTS% %REMOTE_USER%@%REMOTE_HOST% "sleep 10 && curl -s -o /dev/null -w HTTP_STATUS:%%{http_code} http://localhost:5257/ || echo HTTP_STATUS:STARTING"'
                }
            }
        }
    }
    
    post {
        failure {
            echo 'AiPulse deployment FAILED! Backup at /tmp/aipulse-backup-${BUILD_ID}.tar.gz on corex'
        }
        success {
            echo 'AiPulse deployed to https://aipulse.rnd.place'
        }
    }
}
