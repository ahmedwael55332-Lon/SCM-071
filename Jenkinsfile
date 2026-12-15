pipeline {
    agent any

    environment {
        NAMESPACE        = 'scm-4072'
        SERVICE_A_IMAGE  = 'scm-4072-booking-service'
        SERVICE_B_IMAGE  = 'scm-4072-ticket-capacity-service'
        JWT_SIGNING_KEY  = credentials('scm-4072-jwt-signing-key')
    }

    stages {
        stage('Checkout') {
            steps {
                checkout scm
                script {
                    env.GIT_TAG = sh(script: 'git rev-parse --short HEAD', returnStdout: true).trim()
                }
            }
        }

        stage('Restore & Build') {
            steps {
                sh 'dotnet restore SCM-4072.sln'
                sh 'dotnet build SCM-4072.sln --no-restore -c Release'
            }
        }

        stage('Integration Tests') {
            steps {
                sh 'dotnet build SCM-4072.sln -c Debug'
                sh 'dotnet run --project tests/IntegrationTests --no-build'
            }
        }

        stage('Docker Build') {
            steps {
                sh "docker build -f src/TicketCapacityService/Dockerfile -t ${SERVICE_B_IMAGE}:${env.GIT_TAG} -t ${SERVICE_B_IMAGE}:v1.0.0 ."
                sh "docker build -f src/BookingService/Dockerfile -t ${SERVICE_A_IMAGE}:${env.GIT_TAG} -t ${SERVICE_A_IMAGE}:v1.0.0 ."
            }
        }

        stage('Deploy to Kubernetes') {
            steps {
                sh 'kubectl apply -f k8s/00-namespace.yaml'
                sh 'kubectl create secret generic scm-4072-jwt-secret -n scm-4072 --from-literal=jwt-signing-key="$JWT_SIGNING_KEY" --dry-run=client -o yaml | kubectl apply -f -'
                sh 'kubectl apply -f k8s/02-ticket-capacity.yaml'
                sh 'kubectl apply -f k8s/03-booking.yaml'
                sh "kubectl set image deployment/ticket-capacity-service -n ${NAMESPACE} ticket-capacity-service=${SERVICE_B_IMAGE}:${env.GIT_TAG}"
                sh "kubectl set image deployment/booking-service -n ${NAMESPACE} booking-service=${SERVICE_A_IMAGE}:${env.GIT_TAG}"
                sh "kubectl rollout status deployment/ticket-capacity-service -n ${NAMESPACE} --timeout=120s"
                sh "kubectl rollout status deployment/booking-service -n ${NAMESPACE} --timeout=120s"
            }
        }
    }
}
